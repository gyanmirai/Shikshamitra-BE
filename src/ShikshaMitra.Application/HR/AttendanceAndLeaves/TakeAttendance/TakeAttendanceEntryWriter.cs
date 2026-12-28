using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Common;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.AttendanceImports;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.HR.WorkShifts;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.HR.AttendanceAndLeaves.TakeAttendance;

[RemoteService(false)]
public partial class TakeAttendanceEntryWriter(
	IRepository<Employee, Guid> employeeRepository,
	IEmployeeAttendanceRepository employeeAttendanceRepository,
	EmployeeShiftResolver shiftResolver,
	HrPolicyResolver policyResolver,
	HrAttendanceTimeZoneStore timeZones)
	: ApplicationService, ITransientDependency
{
	private const int AttendanceRemarksMaxLength = 512;

	// Device posting only needs the locked day. Resolve editor services when preparing an edit.
	private AttendancePolicyWorkedTimeEvaluator WorkedTime =>
		LazyServiceProvider.LazyGetRequiredService<AttendancePolicyWorkedTimeEvaluator>();

	internal sealed record LockedAttendanceDay(
		IReadOnlyDictionary<Guid, IAttendanceEmployee> Employees,
		IReadOnlyDictionary<Guid, EmployeeWorkShift> Shifts,
		Lazy<Task<AttendanceLateReadBatch>> History,
		Lazy<Task<AttendanceSchoolTimeZoneSetting>> Zone,
		Func<Guid, Task<HrResolvedPolicies>> Policies,
		IDisposable PolicyReads) : IDisposable
	{
		public void Dispose() => PolicyReads.Dispose();
	}

	internal async Task<LockedAttendanceDay> LoadLockedDayAsync(List<Guid> staff, DateOnly date)
	{
		var tenant = CurrentTenant.Id;
		using var employeeReads = employeeRepository.DisableTracking();
		var employees = await employeeRepository.GetListAsync(x => x.TenantId == tenant && staff.Contains(x.Id));
		var shifts = await shiftResolver.ForDateAsync(staff, date);
		return CreateLockedDay(staff, date, employees, shifts);
	}

	// The school and ordered employee locks must be held before reading these facts.
	internal async Task<(LockedAttendanceDay Day, bool HasLaterPunch)> LoadLockedDeviceDayAsync(List<Guid> staff, DateOnly date)
	{
		var tenant = CurrentTenant.Id;
		var ids = staff.Distinct().ToArray();
		var end = new DateOnly(date.Year, date.Month, DateTime.DaysInMonth(date.Year, date.Month));
		using var employeeReads = employeeRepository.DisableTracking();
		var employees = await employeeRepository.GetQueryableAsync();
		var assignments = await shiftResolver.QueryForDateAsync(ids, date);
		var marks = (await employeeAttendanceRepository.GetQueryableAsync()).Where(x => x.TenantId == tenant);
		var rows = await AsyncExecuter.ToListAsync(
			from employee in employees
			// Keep the required role's school filter when projecting instead of loading the employee aggregate.
			where employee.TenantId == tenant && employee.Role!.TenantId == tenant && Enumerable.Contains(ids, employee.Id)
			join assignment in assignments on employee.Id equals assignment.EmployeeId into schedule
			from shift in schedule.DefaultIfEmpty()
			select new
			{
				Employee = new AttendanceEmployeeSnapshot(employee.Id, employee.TenantId, employee.UserId,
					employee.EmployeeCode, employee.FirstName, employee.LastName, employee.RoleId, employee.Department,
					employee.EmployeeGroup, employee.GenderType, employee.DateOfJoining, employee.CreationTime,
					employee.EmployeeStatusType, employee.StatusEffectiveDate),
				Shift = shift,
				HasMark = marks.Any(x => x.EmployeeId == employee.Id && x.AttendanceDate == date),
				HasLaterPunch = marks.Any(x => x.EmployeeId == employee.Id && x.AttendanceDate > date &&
					x.AttendanceDate <= end && x.SchoolLocalTimeIn.HasValue && x.SchoolLocalTimeOut.HasValue)
			});

		// An employee removed since receipt may still have a mark that must be preserved.
		if (rows.Any(row => row.HasMark) || (rows.Count < ids.Length &&
			await AsyncExecuter.AnyAsync(marks.Where(x => Enumerable.Contains(ids, x.EmployeeId) && x.AttendanceDate == date))))
			throw new BusinessException(HRErrorCodes.AttendanceDeviceExistingMark);

		var shifts = rows.Where(row => row.Shift != null)
			.ToDictionary(row => row.Employee.Id, row => EmployeeShiftResolver.Snapshot(row.Shift!));
		return (CreateLockedDay(staff, date, rows.Select(row => row.Employee), shifts), rows.Any(row => row.HasLaterPunch));
	}

	private LockedAttendanceDay CreateLockedDay(List<Guid> staff, DateOnly date, IEnumerable<IAttendanceEmployee> employees,
		IReadOnlyDictionary<Guid, EmployeeWorkShift> shifts)
	{
		var tenant = CurrentTenant.Id;
		var byId = employees.ToDictionary(x => x.Id);
		return new(byId, shifts, new(ReadHistoryAsync), new(() => timeZones.ResolveAsync(null, null)),
			id => policyResolver.ResolveAsync(id, date.ToDateTime(TimeOnly.MinValue), includeSteps: false),
			policyResolver.BeginReadBatch(byId.Values, restrictAssignmentsToPage: true));

		// Most days need no late history. When they do, read only this day's staff and earlier punches this month.
		async Task<AttendanceLateReadBatch> ReadHistoryAsync()
		{
			var monthStart = new DateOnly(date.Year, date.Month, 1);
			using var tracking = employeeAttendanceRepository.DisableTracking();
			var rows = await employeeAttendanceRepository.GetListAsync(x => x.TenantId == tenant &&
				staff.Contains(x.EmployeeId) && x.AttendanceDate >= monthStart && x.AttendanceDate < date &&
				(x.TimeIn.HasValue || x.SchoolLocalTimeIn.HasValue));
			var assignments = await shiftResolver.LoadAsync(staff, monthStart, date);
			return new(rows.ToLookup(row => row.EmployeeId), assignments.ToLookup(shift => shift.EmployeeId));
		}
	}

	internal async Task<TakeAttendanceSavedEntry> ApplyAsync(PreparedTakeAttendanceEntry entry)
	{
		if (entry.Existing is not { } existing)
		{
			await employeeAttendanceRepository.InsertAsync(entry.Desired, autoSave: false);
			return new TakeAttendanceSavedEntry(entry.Employee, entry.Desired);
		}

		var desired = entry.Desired;
		if (entry.MetadataOnly)
		{
			existing.Remarks = desired.Remarks;
			existing.HolidayWorkReason = desired.HolidayWorkReason;
			return new TakeAttendanceSavedEntry(entry.Employee, existing, AttendanceFactsChanged: false);
		}

		var hadAcceptedHalfDay = AttendancePunchEditProtection.HasAcceptedHalfDayContext(existing);
		existing.StatusType = desired.StatusType;
		existing.Source = desired.Source;
		existing.TimeIn = desired.TimeIn;
		existing.TimeOut = desired.TimeOut;
		existing.SchoolLocalTimeIn = desired.SchoolLocalTimeIn;
		existing.SchoolLocalTimeOut = desired.SchoolLocalTimeOut;
		existing.ResolvedPunchInUtc = desired.ResolvedPunchInUtc;
		existing.ResolvedPunchOutUtc = desired.ResolvedPunchOutUtc;
		existing.CanonicalPunchAdopted = desired.CanonicalPunchAdopted;
		existing.AcceptedSchoolTimeZoneId = desired.AcceptedSchoolTimeZoneId;
		existing.AcceptedHalfDayLeaveId = desired.AcceptedHalfDayLeaveId;
		existing.AcceptedExpectedWorkStart = desired.AcceptedExpectedWorkStart;
		existing.AcceptedExpectedWorkEnd = desired.AcceptedExpectedWorkEnd;
		existing.AcceptedHalfDayOutcome = desired.AcceptedHalfDayOutcome;
		existing.AcceptedHalfDayCaptureMode = desired.AcceptedHalfDayCaptureMode;
		existing.EducationMediumStageId = desired.EducationMediumStageId;
		existing.Remarks = desired.Remarks;
		existing.HolidayWorkReason = desired.HolidayWorkReason;
		await employeeAttendanceRepository.UpdateAsync(existing, autoSave: false);
		return new TakeAttendanceSavedEntry(entry.Employee, existing, HadAcceptedHalfDay: hadAcceptedHalfDay);
	}

	private static BusinessException ApprovedLeaveConflict(Guid employeeId, DateOnly date, string reason) =>
		new BusinessException(HRErrorCodes.TakeAttendanceApprovedLeaveMutationNotAllowed)
			.WithData("employeeId", employeeId).WithData("attendanceDate", date).WithData("reason", reason);

	internal static void EnsureEmployeeCanTakeAttendanceOnDate(
		IAttendanceEmployee employee,
		DateOnly attendanceDate)
	{
		var effectiveStartDate = employee.DateOfJoining
			?? DateOnly.FromDateTime(employee.CreationTime.Date);

		if (effectiveStartDate <= attendanceDate && IsEmployeeAttendanceEligibleOnDate(employee, attendanceDate))
		{
			return;
		}

		throw new BusinessException(HRErrorCodes.TakeAttendanceEmployeeNotActiveOnDate)
			.WithData("employeeId", employee.Id)
			.WithData("attendanceDate", attendanceDate)
			.WithData("effectiveStartDate", effectiveStartDate);
	}

	private static bool IsEmployeeAttendanceEligibleOnDate(IAttendanceEmployee employee, DateOnly attendanceDate)
	{
		return EmployeeLifecycleEligibility.IsAttendanceEligibleOnDate(
			employee.EmployeeStatusType,
			employee.StatusEffectiveDate,
			attendanceDate);
	}

	private static AttendanceRecordSource ResolveManualSaveSource(
		AttendanceCaptureMode captureMode,
		bool hasAnyTime)
	{
		if (captureMode == AttendanceCaptureMode.ManualStatus)
		{
			return AttendanceRecordSource.Manual;
		}

		if (captureMode == AttendanceCaptureMode.Integrated)
		{
			return AttendanceRecordSource.Correction;
		}

		return hasAnyTime ? AttendanceRecordSource.ManualTime : AttendanceRecordSource.Manual;
	}
}

internal sealed record PreparedTakeAttendanceEntry(IAttendanceEmployee Employee, EmployeeAttendance? Existing,
	EmployeeAttendance Desired, bool MetadataOnly, IReadOnlyList<string>? Warnings = null, string? HolidayWorkReason = null);
