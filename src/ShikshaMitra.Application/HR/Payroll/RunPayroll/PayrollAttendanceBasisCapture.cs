using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.Services;
using ShikshaMitra.HR.Payroll.Settings;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.HR.WorkShifts;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

public class PayrollAttendanceBasisCapture(
	IEmployeeLeaveRepository leaves,
	HrAttendanceWorkCalendarResolver policies,
	HrAttendanceTimeZoneStore zones,
	ICurrentTenant tenant,
	IAsyncQueryableExecuter queries) : ITransientDependency
{
	internal PayrollAttendanceBasisBatch BeginBatch(IReadOnlyCollection<Employee> employees, DateOnly first)
		=> new(policies, zones, tenant.Id, employees, first);

	internal async Task<ILookup<Guid, PayrollCoverageFact>> ReadApprovedAsync(
		List<Guid> ids, DateOnly first, DateOnly last)
	{
		var query = await leaves.GetQueryableAsync();
		return (await queries.ToListAsync(query.Where(leave => ids.Contains(leave.EmployeeId) &&
			leave.Status == EmployeeLeaveStatusType.Approved && leave.HalfDay &&
			leave.StartDateOnly <= last && leave.EndDateOnly >= first)
			.Select(leave => new PayrollCoverageFact(leave.EmployeeId, leave.Id, leave.StartDateOnly, leave.EndDateOnly,
				leave.ShiftHalf, leave.ApprovedSchoolTimeZoneId, leave.ApprovedLeaveStart, leave.ApprovedLeaveEnd,
				leave.ApprovedExpectedWorkStart, leave.ApprovedExpectedWorkEnd, leave.ApprovedShiftAssignmentId)))).ToLookup(leave => leave.EmployeeId);
	}

}

// One sequential preview calculation owns this scope. Corrections and status-only
// rosters never need the calendar or tenant time zone.
internal sealed class PayrollAttendanceBasisBatch(
	HrAttendanceWorkCalendarResolver policies, HrAttendanceTimeZoneStore zones,
	Guid? school, IReadOnlyCollection<Employee> employees, DateOnly first) : IDisposable
{
	private readonly DateOnly last = first.AddMonths(1).AddDays(-1);
	private AttendanceSchoolTimeZoneSetting defaultZone;
	private IDisposable? calendarBatch;

	public void Dispose() => calendarBatch?.Dispose();

	internal async Task<PayrollBasisCaptureResult> CaptureAsync(Employee employee, string month,
		Guid revision, IReadOnlyList<EmployeeAttendance> source, IEnumerable<PayrollCoverageFact> approvals,
		EmployeeWorkSchedule? schedule, PayrollBasisDaysResult basis, AttendancePolicy monthlyPolicy,
		IReadOnlyDictionary<DateOnly, PayrollLeaveUnits>? leaveUnits)
	{
		var approved = approvals.ToList();
		var required = source.Any(AttendancePunchEditProtection.HasAcceptedAttendanceEvidence) ||
			approved.Any(leave => leave.HasEvidence && DaysOf(leave).Any(date => leaveUnits?.ContainsKey(date) == true));
		if (!required) return new(null, null, false);
		if (employee.TenantId is not Guid tenantId || tenantId != school)
			return new(FrozenPayrollAttendanceBasis.CurrentVersion, null, true);

		if (calendarBatch is null)
		{
			defaultZone = await zones.ReadAsync();
			calendarBatch = await policies.BeginReadBatchAsync(employees, first, last);
		}

		var rowByDate = source.ToDictionary(row => row.AttendanceDate);
		var flags = false;
		var currentZoneUnavailable = false;
		var days = new List<FrozenPayrollDay>(last.Day);
		FrozenAttendancePolicy? previousPolicy = null;
		for (var date = first; date <= last; date = date.AddDays(1))
		{
			var row = rowByDate.GetValueOrDefault(date);
			var units = leaveUnits?.GetValueOrDefault(date);
			var assignment = schedule?.Assignments.SingleOrDefault(item => item.Covers(date));
			var employment = EmployeeLifecycleEligibility.GetEffectiveEmploymentStartDate(employee) <= date &&
				EmployeeLifecycleEligibility.IsAttendanceEligibleOnDate(employee.EmployeeStatusType,
					employee.StatusEffectiveDate, employee.StatusLastChangedAt, date);
			var evidence = PayrollDayEvidence.Resolve(date, row, approved, assignment, units, defaultZone.Key);
			flags |= evidence.RequiresReview;
			FrozenAttendancePolicy? dailyPolicy = null;
			if (employment && assignment != null)
			{
				try
				{
					dailyPolicy = previousPolicy is not null && policies.CanReuseAttendanceCalendar(employee.Id, date.AddDays(-1), date)
						? previousPolicy
						: FrozenAttendancePolicy.From((await policies.ResolveAttendanceAsync(employee.Id, date.ToDateTime(TimeOnly.MinValue))).Policy);
				}
				catch (Exception error) when (error is BusinessException or EntityNotFoundException)
				{
					if (evidence.Mode == FrozenAttendanceMode.ApprovedHalfTimed) flags = true;
				}
			}
			previousPolicy = dailyPolicy;
			var fallback = evidence.MayUseCurrentZone && employment &&
				assignment is not null && assignment.EndTime > assignment.StartTime &&
				basis.WorkingUnitsByDate?.GetValueOrDefault(date) > 0m &&
				(units is null || units.PaidUnits + units.UnpaidUnits < 1m) &&
				dailyPolicy is { CaptureMode: not AttendanceCaptureMode.ManualStatus };
			if (fallback && defaultZone.Zone is null)
			{
				currentZoneUnavailable = true;
				flags = true;
			}
			days.Add(FreezeDay(date, row, assignment, evidence, units, dailyPolicy, employment, fallback, basis));
		}

		var frozen = new FrozenPayrollAttendanceBasis(FrozenPayrollAttendanceBasis.CurrentVersion, tenantId, employee.Id, monthlyPolicy.AcademicYearId, month,
			revision, null, basis.BasisDays, basis.EffectiveMode, basis.UsedTenantDefault, FrozenAttendancePolicy.From(monthlyPolicy), days);
		try { frozen.Validate(); }
		catch (BusinessException) { flags = true; }
		return new(FrozenPayrollAttendanceBasis.CurrentVersion, flags ? null : frozen, flags, currentZoneUnavailable);

		IEnumerable<DateOnly> DaysOf(PayrollCoverageFact fact)
		{
			for (var date = fact.Start < first ? first : fact.Start; date <= fact.End && date <= last; date = date.AddDays(1))
				yield return date;
		}
	}

	private static FrozenPayrollDay FreezeDay(DateOnly date, EmployeeAttendance? row, EmployeeShiftAssignment? assignment,
		PayrollDayEvidence evidence, PayrollLeaveUnits? units, FrozenAttendancePolicy? dailyPolicy, bool employment,
		bool fallback, PayrollBasisDaysResult basis)
	{
		var approvedMode = evidence.ApprovedHalf;
		var leave = approvedMode ? evidence.Leave : null;
		var maxUnits = employment ? basis.WorkingUnitsByDate?.GetValueOrDefault(date) ?? 0m : 0m;
		var arrival = new AttendancePunchEvidence(row?.TimeIn, row?.SchoolLocalTimeIn, row?.ResolvedPunchInUtc);
		var departure = new AttendancePunchEvidence(row?.TimeOut, row?.SchoolLocalTimeOut, row?.ResolvedPunchOutUtc);
		var start = approvedMode ? leave?.WorkStart : assignment?.StartTime;
		var acceptedArrival = LateArrival(row, evidence, employment, arrival, departure);
		var lateRole = FrozenLateRole.Create(acceptedArrival, start);
		return new FrozenPayrollDay(date, evidence.Mode, row is not null, row?.StatusType, arrival, departure,
			evidence.Mode.HasValue || fallback ? evidence.Zone : null, fallback, evidence.Unresolved, employment, maxUnits,
			approvedMode && units is null ? new PayrollLeaveUnits(0m, 0m) : units,
			leave?.Id, leave?.LeaveStart, leave?.LeaveEnd,
			leave?.WorkStart, leave?.WorkEnd, approvedMode ? row?.AcceptedHalfDayOutcome : null,
			assignment?.StartTime, assignment?.EndTime, dailyPolicy,
			lateRole, lateRole, lateRole, row?.IsHolidayWork == true);
	}

	private static TimeOnly? LateArrival(EmployeeAttendance? row, PayrollDayEvidence evidence,
		bool employment, AttendancePunchEvidence arrival, AttendancePunchEvidence departure)
	{
		var sentinel = row?.StatusType == EmployeeAttendanceStatusType.FullDayLeave &&
			!arrival.IsCanonical && !departure.IsCanonical &&
			arrival.LegacyValue?.TimeOfDay == TimeSpan.Zero && departure.LegacyValue?.TimeOfDay == TimeSpan.Zero;
		var ordinary = employment && row?.IsHolidayWork != true && !evidence.ApprovedHalf && !sentinel;
		var completeHalf = employment && evidence.Mode == FrozenAttendanceMode.ApprovedHalfTimed &&
			arrival.IsCanonical && departure.IsCanonical && departure.UtcInstant > arrival.UtcInstant &&
			departure.SchoolClock > arrival.SchoolClock;
		return completeHalf ? arrival.SchoolClock : ordinary
			? AttendancePolicyLateArrivalEvaluator.ArrivalClock(arrival.SchoolClock, arrival.LegacyValue) : null;
	}
}

internal sealed record PayrollCoverageFact(Guid EmployeeId, Guid Id, DateOnly Start, DateOnly End, LeaveShiftHalf? Half,
	string? Zone, TimeOnly? LeaveStart, TimeOnly? LeaveEnd, TimeOnly? WorkStart, TimeOnly? WorkEnd, Guid? ShiftAssignmentId)
{
	public bool HasEvidence => Half.HasValue || Zone is not null || LeaveStart.HasValue || LeaveEnd.HasValue ||
		WorkStart.HasValue || WorkEnd.HasValue || ShiftAssignmentId.HasValue;
}

internal sealed record PayrollBasisCaptureResult(int? RequiredVersion, FrozenPayrollAttendanceBasis? Basis, bool RequiresCoverageReview,
	bool CurrentZoneUnavailable = false);
