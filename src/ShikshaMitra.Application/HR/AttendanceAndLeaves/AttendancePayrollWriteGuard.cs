using System;
using System.Linq;
using ShikshaMitra.HR.AttendanceAndLeaves.TakeAttendance;
using ShikshaMitra.HR.Policies;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Timing;
using System.Collections.Generic;
using System.Threading.Tasks;
using ShikshaMitra.HostTenants;
using Volo.Abp;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public class AttendancePayrollWriteGuard(
	HrAvailabilityWriteGuard availability,
	StaffHolidayReader staffHolidays,
	IStaffAttendanceDayLockRepository dayLocks,
	IClock clock,
	AttendanceRegisterLookupReader lookupReader) : ITransientDependency
{
	/// <param name="holidayWork">People recorded as working on their own holiday, with a reason already supplied.</param>
	public async Task EnsureEditableAsync(IEnumerable<(Guid EmployeeId, DateOnly AttendanceDate)> attendance,
		IReadOnlySet<(Guid EmployeeId, DateOnly AttendanceDate)>? holidayWork = null)
	{
		await availability.LockAndEnsureAvailableAsync();
		await EnsureEditableUnderFenceAsync(attendance, holidayWork);
	}

	internal async Task EnsureLeaveEditableUnderFenceAsync(Guid employeeId, DateOnly start, DateOnly end)
	{
		await EnsurePayrollEditableAsync(Months(start, end).Select(month => (employeeId, month)), HRErrorCodes.LeavePayrollLocked);
	}

	/// <summary>
	/// Returns the last leave day held in a locked payroll month, or null when every month is open.
	/// A leave has one end date, so an open month before a locked one cannot be released on its own.
	/// </summary>
	internal async Task<DateOnly?> FindLastLockedLeaveDayUnderFenceAsync(Guid employeeId, DateOnly start, DateOnly end)
	{
		var locked = await FindLockedLeaveDaysAsync(employeeId, start, end);
		if (locked.OpenBeforeLocked)
			throw new BusinessException(HRErrorCodes.LeavePayrollLocked)
				.WithData("employeeId", employeeId)
				.WithData("month", AttendanceRegisterProjection.ToMonthYear(locked.LastDay!.Value));
		return locked.LastDay;
	}

	internal async Task<(DateOnly? LastDay, bool OpenBeforeLocked)> FindLockedLeaveDaysAsync(Guid employeeId, DateOnly start, DateOnly end)
	{
		var months = Months(start, end).ToList();
		var locks = await lookupReader.BuildLockLookupAsync(months.Select(month => (employeeId, month)));
		var locked = months.Where(month => locks[(employeeId, AttendanceRegisterProjection.ToMonthYear(month))].IsLocked).ToList();
		if (locked.Count == 0) return (null, false);

		var lastDay = locked[^1].AddMonths(1).AddDays(-1);
		return (lastDay < end ? lastDay : end, months.IndexOf(locked[^1]) != locked.Count - 1);
	}

	private static IEnumerable<DateOnly> Months(DateOnly start, DateOnly end)
	{
		var count = (end.Year - start.Year) * 12 + end.Month - start.Month + 1;
		return Enumerable.Range(0, count).Select(new DateOnly(start.Year, start.Month, 1).AddMonths);
	}

	internal async Task EnsureEditableUnderFenceAsync(IEnumerable<(Guid EmployeeId, DateOnly AttendanceDate)> attendance,
		IReadOnlySet<(Guid EmployeeId, DateOnly AttendanceDate)>? holidayWork = null)
	{
		var rows = attendance.ToList();
		if (rows.Count == 0) return;
		await EnsurePayrollEditableAsync(rows, HRErrorCodes.AttendancePayrollLocked);
		var dates = rows.Select(row => row.AttendanceDate).Distinct().Order().ToArray();
		foreach (var date in dates)
			TakeAttendanceDateParser.EnsureNonFuture(date, clock.Now);

		if (await dayLocks.AnyAsync(x => Enumerable.Contains(dates, x.LockDate)))
			throw new BusinessException(HRErrorCodes.TakeAttendanceDayLocked);

		// Each person follows their own calendar, so one group can work while another has the day off.
		var holidays = await staffHolidays.ReadAsync(rows);
		foreach (var (day, holiday) in holidays)
			if (holidayWork?.Contains(day) != true)
				throw new BusinessException(HRErrorCodes.TakeAttendanceHolidayNotAllowed)
					.WithData("employeeId", day.EmployeeId)
					.WithData("attendanceDate", day.Date).WithData("holidayName", holiday);
		foreach (var day in holidayWork ?? new HashSet<(Guid, DateOnly)>())
			if (!holidays.ContainsKey(day))
				throw new BusinessException(HRErrorCodes.AttendanceHolidayWorkOnWorkingDay)
					.WithData("employeeId", day.EmployeeId).WithData("attendanceDate", day.AttendanceDate);
	}

	private async Task EnsurePayrollEditableAsync(IEnumerable<(Guid EmployeeId, DateOnly AttendanceDate)> attendance, string errorCode)
	{
		var locks = await lookupReader.BuildLockLookupAsync(attendance);
		foreach (var (key, state) in locks)
		{
			if (state.IsLocked)
			{
				throw new BusinessException(errorCode)
					.WithData("employeeId", key.EmployeeId)
					.WithData("month", key.MonthYear);
			}
		}
	}
}
