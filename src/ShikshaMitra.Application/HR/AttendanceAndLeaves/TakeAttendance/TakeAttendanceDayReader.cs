using ShikshaMitra.HR.WorkShifts;
using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Common;
using ShikshaMitra.HR;
using ShikshaMitra.HR.AttendanceAndLeaves.TakeAttendance;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Policies;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Volo.Abp.Timing;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public class TakeAttendanceDayReader(
	IEmployeeAttendanceRepository employeeAttendanceRepository,
	IEmployeeLeaveRepository employeeLeaveRepository,
	IStaffAttendanceDayLockRepository staffAttendanceDayLockRepository,
	TakeAttendanceAccessService accessService,
	TakeAttendanceHolidayReader holidayReader,
	StaffHolidayReader staffHolidays,
	HrEmployeeScopeQueryService hrEmployeeScopeQueryService,
	EmployeeShiftResolver shiftResolver,
	AttendanceCaptureModeLookupResolver captureModeLookupResolver,
	HrSchoolClock schoolClock,
	IAsyncQueryableExecuter asyncExecuter)
	: ITransientDependency
{
	public async Task<TakeAttendanceDayResponse> GetDayAsync(GetTakeAttendanceDayInput input)
	{
		var readPage = await PreparePagesAsync(input);
		return await readPage(input.SkipCount, input.MaxResultCount <= 0 ? 50 : input.MaxResultCount);
	}

	internal async Task<Func<int, int, Task<TakeAttendanceDayResponse>>> PreparePagesAsync(GetTakeAttendanceDayInput input)
	{
		var date = TakeAttendanceDateParser.ParseNonFutureDate(input.AttendanceDate, await schoolClock.TodayAsync());
		var dateOnly = DateOnly.FromDateTime(date);

		var scope = await accessService.EnsureCanOperateAttendanceAsync();
		var locked = await staffAttendanceDayLockRepository.FindAsync(dateOnly);
		var holiday = await holidayReader.FindHolidayAsync(dateOnly);
		var holidayReason = holiday == null ? null : $"Holiday: {holiday.HolidayName}";

		var empQuery = await hrEmployeeScopeQueryService.BuildScopedEmployeeQueryAsync(
			scope,
			new HrEmployeeScopeOptions
			{
				ActiveOnOrAfter = dateOnly,
				JoinedOnOrBefore = dateOnly
			});

		if (!string.IsNullOrWhiteSpace(input.Department))
		{
			var d = input.Department.Trim().ToLowerInvariant();
			empQuery = empQuery.Where(e => e.Department != null && e.Department.ToLower().Contains(d));
		}

		if (input.IsTeaching.HasValue)
		{
			empQuery = input.IsTeaching.Value
				? empQuery.Where(e => e.EmployeeGroup == EmployeeGroupType.Teaching)
				: empQuery.Where(e => e.EmployeeGroup != EmployeeGroupType.Teaching);
		}

		if (input.RoleId.HasValue)
		{
			empQuery = empQuery.Where(e => e.RoleId == input.RoleId.Value);
		}

		if (!string.IsNullOrWhiteSpace(input.Search))
		{
			var s = input.Search.Trim().ToLowerInvariant();
			empQuery = empQuery.Where(e =>
				(((e.FirstName ?? "") + " " + (e.MiddleName ?? "")).Trim() + " " + (e.LastName ?? "")).Trim().ToLower().Contains(s) ||
				(e.EmployeeCode ?? "").ToLower().Contains(s) ||
				(e.MobileNo ?? "").ToLower().Contains(s));
		}

		var employeeIds = empQuery.Select(e => e.Id);
		var totalCount = await asyncExecuter.CountAsync(employeeIds);
		var attendanceQuery = (await employeeAttendanceRepository.GetQueryableAsync())
			.Where(a => a.AttendanceDate == dateOnly);
		var approvedLeaveQuery = (await employeeLeaveRepository.GetQueryableAsync())
			.Where(l => l.Status == EmployeeLeaveStatusType.Approved &&
				l.StartDateOnly <= dateOnly && l.EndDateOnly >= dateOnly);

		var holidayByEmployee = totalCount > 0 && await staffHolidays.AnyOnAsync(dateOnly)
			? (await staffHolidays.ReadAsync((await asyncExecuter.ToListAsync(employeeIds)).Select(id => (id, dateOnly))))
				.ToDictionary(x => x.Key.EmployeeId, x => x.Value)
			: [];
		var summary = new TakeAttendanceSummaryDto();
		if (totalCount > 0)
		{
			var scopedAttendance = attendanceQuery.Where(a => employeeIds.Contains(a.EmployeeId));
			var statusCounts = await asyncExecuter.ToListAsync(scopedAttendance
				.GroupBy(a => a.StatusType)
				.Select(g => new { Status = g.Key, Count = g.Count() }));
			var markedIds = scopedAttendance.Select(a => a.EmployeeId);
			summary.Present = statusCounts.FirstOrDefault(x => x.Status == EmployeeAttendanceStatusType.Present)?.Count ?? 0;
			summary.HalfDay = statusCounts.FirstOrDefault(x => x.Status == EmployeeAttendanceStatusType.HalfDayLeave)?.Count ?? 0;
			summary.Absent = statusCounts.FirstOrDefault(x => x.Status == EmployeeAttendanceStatusType.FullDayLeave)?.Count ?? 0;
			summary.OnLeave = await asyncExecuter.CountAsync(approvedLeaveQuery
				.Where(l => employeeIds.Contains(l.EmployeeId) && !markedIds.Contains(l.EmployeeId))
				.Select(l => l.EmployeeId)
				.Distinct());
			if (holidayByEmployee.Count > 0)
			{
				var accounted = (await asyncExecuter.ToListAsync(markedIds.Concat(approvedLeaveQuery
					.Where(l => employeeIds.Contains(l.EmployeeId)).Select(l => l.EmployeeId)))).ToHashSet();
				summary.OnHoliday = holidayByEmployee.Keys.Count(id => !accounted.Contains(id));
			}
			summary.NotMarked = totalCount - statusCounts.Sum(x => x.Count) - summary.OnLeave - summary.OnHoliday;
		}

		return async (skip, size) =>
		{
			var response = new TakeAttendanceDayResponse
			{
				TotalCount = totalCount,
				Date = dateOnly,
				IsDayLocked = locked != null,
				IsHoliday = holiday != null,
				HolidayName = holiday?.HolidayName,
				HolidayReason = holidayReason,
				LockedByUserId = locked?.LockedByUserId,
				LockedAt = locked?.LockedAt,
				Summary = summary
			};

			if (skip >= totalCount)
			{
				return response;
			}

			var employees = await asyncExecuter.ToListAsync(empQuery
				.OrderBy(e => e.FirstName).ThenBy(e => e.LastName).ThenBy(e => e.Id)
				.Skip(skip).Take(size)
				.Select(e => new TakeAttendanceDayProjection.EmployeeRow(
					e.Id, e.EmployeeGroup, e.FirstName, e.MiddleName, e.LastName, e.EmployeeCode, e.Department, e.UserId == scope.UserId)));

			var ids = employees.Select(e => e.Id).ToList();
			var attendanceRows = await asyncExecuter.ToListAsync(attendanceQuery
				.Where(a => ids.Contains(a.EmployeeId))
				.Select(a => new TakeAttendanceDayProjection.AttendanceRow(
					a.EmployeeId, a.StatusType, a.TimeIn, a.TimeOut, a.Remarks, a.HolidayWorkReason, a.Source, a.SchoolLocalTimeIn, a.SchoolLocalTimeOut,
					a.AcceptedSchoolTimeZoneId != null || a.CanonicalPunchAdopted == true ||
					a.SchoolLocalTimeIn != null || a.SchoolLocalTimeOut != null || a.ResolvedPunchInUtc != null || a.ResolvedPunchOutUtc != null ||
					a.AcceptedHalfDayLeaveId != null || a.AcceptedExpectedWorkStart != null || a.AcceptedExpectedWorkEnd != null ||
					a.AcceptedHalfDayCaptureMode != null || a.AcceptedHalfDayOutcome != null)));
			var attendanceByEmployee = attendanceRows.GroupBy(a => a.EmployeeId)
				.ToDictionary(g => g.Key, g => g.First());
			var approvedLeaves = await asyncExecuter.ToListAsync(approvedLeaveQuery
				.Where(l => ids.Contains(l.EmployeeId))
				.Select(l => new ApprovedAttendanceLeaveRow(l.Id, l.EmployeeId, l.HalfDay, l.StartDate, l.EndDate,
					l.ShiftHalf != null || l.ApprovedLeaveStart != null || l.ApprovedLeaveEnd != null ||
					l.ApprovedExpectedWorkStart != null || l.ApprovedExpectedWorkEnd != null ||
					l.ApprovedSchoolTimeZoneId != null || l.ApprovedShiftAssignmentId != null,
					l.ApprovedSchoolTimeZoneId, l.ApprovedLeaveStart, l.ApprovedLeaveEnd, l.ApprovedExpectedWorkStart,
					l.ApprovedExpectedWorkEnd, l.ShiftHalf)));
			var leaveByEmployee = approvedLeaves.GroupBy(l => l.EmployeeId)
				.ToDictionary(g => g.Key, g => g.OrderBy(l => l.HalfDay).ThenBy(l => l.StartDate).ThenBy(l => l.LeaveId).First());
			var shifts = await shiftResolver.ForDateAsync(ids, dateOnly);
			var captureRules = await captureModeLookupResolver.ResolveForDateOrDefaultAsync(ids, dateOnly);

			response.Items = TakeAttendanceDayProjection.BuildRows(employees, attendanceByEmployee, leaveByEmployee,
				shifts, captureRules, date, holidayByEmployee);
			if (employees.Any(e => e.IsOwnAttendance) && await accessService.CanEditOwnAttendanceAsync())
				foreach (var row in response.Items.Where(x => x.IsOwnAttendance))
					row.CanEditOwnAttendance = true;
			var distinctCaptureModes = response.Items.Select(x => x.CaptureMode)
				.Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToList();
			if (distinctCaptureModes.Count == 1)
			{
				response.CaptureMode = distinctCaptureModes[0];
			}

			return response;
		};
	}
}
