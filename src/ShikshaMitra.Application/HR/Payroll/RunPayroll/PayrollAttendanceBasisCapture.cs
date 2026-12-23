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
		for (var date = first; date <= last; date = date.AddDays(1))
		{
			var row = rowByDate.GetValueOrDefault(date);
			var active = approved.Where(leave => date >= leave.Start && date <= leave.End).ToList();
			var leave = active.Count == 1 ? active[0] : null;
			var marked = leave?.HasEvidence == true;
			var units = leaveUnits?.GetValueOrDefault(date);
			var assignment = schedule?.Assignments.SingleOrDefault(item => item.Covers(date));
			var employment = EmployeeLifecycleEligibility.GetEffectiveEmploymentStartDate(employee) <= date &&
				EmployeeLifecycleEligibility.IsAttendanceEligibleOnDate(employee.EmployeeStatusType,
					employee.StatusEffectiveDate, employee.StatusLastChangedAt, date);
			var maxUnits = employment ? basis.EffectiveMode == DayCalculationType.WorkingDays
				? basis.WorkingUnitsByDate?.GetValueOrDefault(date) ?? 0m : 1m : 0m;
			FrozenAttendanceMode? mode = null;
			var acceptedHalf = ClaimsAcceptedHalf(row);
			var protectedRow = AttendancePunchEditProtection.HasAcceptedAttendanceEvidence(row);
			var zone = protectedRow ? row!.AcceptedSchoolTimeZoneId : marked ? leave!.Zone : defaultZone.Key;
			var unresolved = active.Count > 0 && !marked;
			if (active.Count > 1 && active.Any(item => item.HasEvidence)) flags = true;
			if (marked && row is null && units is not null) mode = FrozenAttendanceMode.ApprovedHalfNoAttendance;
			else if (protectedRow || row is not null && marked)
			{
				mode = !acceptedHalf ? FrozenAttendanceMode.CanonicalOrdinary : row!.AcceptedHalfDayCaptureMode switch
				{
					AcceptedHalfDayCaptureMode.Timed => FrozenAttendanceMode.ApprovedHalfTimed,
					AcceptedHalfDayCaptureMode.StatusOnly => FrozenAttendanceMode.ApprovedHalfStatusOnly,
					_ => null
				};
			}
			var approvedMode = mode is FrozenAttendanceMode.ApprovedHalfNoAttendance or FrozenAttendanceMode.ApprovedHalfTimed
				or FrozenAttendanceMode.ApprovedHalfStatusOnly;
			if (acceptedHalf && (!marked || row!.AcceptedHalfDayLeaveId != leave!.Id ||
					row.AcceptedExpectedWorkStart != leave.WorkStart || row.AcceptedExpectedWorkEnd != leave.WorkEnd ||
					row.AcceptedHalfDayOutcome is null || !approvedMode) ||
				marked && row is not null && (!acceptedHalf || !CoverageMatches(leave!, assignment, date)) ||
				mode.HasValue && HrAttendanceTimeZoneStore.TryResolve(zone) is null ||
				marked && protectedRow && !string.Equals(zone, leave!.Zone, StringComparison.Ordinal))
				flags = true;

			FrozenAttendancePolicy? dailyPolicy = null;
			if (employment && assignment != null)
			{
				try
				{
					var daily = await policies.ResolveAttendanceAsync(employee.Id, date.ToDateTime(TimeOnly.MinValue));
					dailyPolicy = FrozenAttendancePolicy.From(daily.Policy);
				}
				catch (Exception error) when (error is BusinessException or EntityNotFoundException)
				{
					if (mode == FrozenAttendanceMode.ApprovedHalfTimed) flags = true;
				}
			}
			var fallback = !protectedRow && !marked && !unresolved && employment &&
				assignment is not null && assignment.EndTime > assignment.StartTime &&
				basis.WorkingUnitsByDate?.GetValueOrDefault(date) > 0m &&
				(units is null || units.PaidUnits + units.UnpaidUnits < 1m) &&
				dailyPolicy is { CaptureMode: not AttendanceCaptureMode.ManualStatus };
			if (fallback && defaultZone.Zone is null)
			{
				currentZoneUnavailable = true;
				flags = true;
			}
			var arrival = new AttendancePunchEvidence(row?.TimeIn, row?.SchoolLocalTimeIn, row?.ResolvedPunchInUtc);
			var departure = new AttendancePunchEvidence(row?.TimeOut, row?.SchoolLocalTimeOut, row?.ResolvedPunchOutUtc);
			var start = approvedMode ? leave?.WorkStart : assignment?.StartTime;
			var sentinel = row?.StatusType == EmployeeAttendanceStatusType.FullDayLeave &&
				!arrival.IsCanonical && !departure.IsCanonical &&
				arrival.LegacyValue?.TimeOfDay == TimeSpan.Zero && departure.LegacyValue?.TimeOfDay == TimeSpan.Zero;
			var ordinary = employment && !approvedMode && !sentinel;
			var completeHalf = employment && mode == FrozenAttendanceMode.ApprovedHalfTimed &&
				arrival.IsCanonical && departure.IsCanonical && departure.UtcInstant > arrival.UtcInstant &&
				departure.SchoolClock > arrival.SchoolClock;
			var acceptedArrival = completeHalf ? arrival.SchoolClock : ordinary
				? AttendancePolicyLateArrivalEvaluator.ArrivalClock(arrival.SchoolClock, arrival.LegacyValue) : null;
			var lateRole = FrozenLateRole.Create(acceptedArrival, start);
			days.Add(new FrozenPayrollDay(date, mode, row is not null, row?.StatusType, arrival, departure,
				mode.HasValue || fallback ? zone : null, fallback, unresolved, employment, maxUnits,
				approvedMode && units is null ? new PayrollLeaveUnits(0m, 0m) : units,
				approvedMode ? leave?.Id : null, approvedMode ? leave?.LeaveStart : null, approvedMode ? leave?.LeaveEnd : null,
				approvedMode ? leave?.WorkStart : null, approvedMode ? leave?.WorkEnd : null, approvedMode ? row?.AcceptedHalfDayOutcome : null,
				assignment?.StartTime, assignment?.EndTime, dailyPolicy,
				lateRole, lateRole, lateRole));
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

	private static bool ClaimsAcceptedHalf(EmployeeAttendance? row) => row is not null && (row.AcceptedHalfDayLeaveId.HasValue ||
		row.AcceptedExpectedWorkStart.HasValue || row.AcceptedExpectedWorkEnd.HasValue ||
		row.AcceptedHalfDayOutcome.HasValue || row.AcceptedHalfDayCaptureMode.HasValue);

	private static bool CoverageMatches(PayrollCoverageFact leave, EmployeeShiftAssignment? assignment, DateOnly date)
	{
		if (assignment == null || leave.Half is null || HrAttendanceTimeZoneStore.TryResolve(leave.Zone) is not { } zone) return false;
		try
		{
			var window = HalfDayLeaveWindowResolver.Resolve(assignment, date, leave.Half.Value, zone);
			return window.LeaveStart == leave.LeaveStart && window.LeaveEnd == leave.LeaveEnd &&
				window.ExpectedWorkStart == leave.WorkStart && window.ExpectedWorkEnd == leave.WorkEnd;
		}
		catch (BusinessException) { return false; }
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
