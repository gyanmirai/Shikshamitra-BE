using System;
using System.Linq;
using ShikshaMitra.HR.AttendanceAndLeaves.TakeAttendance;
using ShikshaMitra.HR.Calendar.Holidays;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Volo.Abp.Timing;
using System.Collections.Generic;
using System.Threading.Tasks;
using ShikshaMitra.HostTenants;
using Volo.Abp;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public class AttendancePayrollWriteGuard(
	HrAvailabilityWriteGuard availability,
	IRepository<Holiday, Guid> holidays,
	IStaffAttendanceDayLockRepository dayLocks,
	IAsyncQueryableExecuter asyncExecuter,
	IClock clock,
	AttendanceRegisterLookupReader lookupReader) : ITransientDependency
{
	public async Task EnsureEditableAsync(IEnumerable<(Guid EmployeeId, DateOnly AttendanceDate)> attendance)
	{
		await availability.LockAndEnsureAvailableAsync();
		await EnsureEditableUnderFenceAsync(attendance);
	}

	internal async Task EnsureLeaveEditableUnderFenceAsync(Guid employeeId, DateOnly start, DateOnly end)
	{
		var months = new List<(Guid EmployeeId, DateOnly AttendanceDate)>();
		for (var month = new DateOnly(start.Year, start.Month, 1); month <= end; month = month.AddMonths(1))
		{
			months.Add((employeeId, month));
			if (month.Year == end.Year && month.Month == end.Month) break;
		}
		await EnsurePayrollEditableAsync(months, HRErrorCodes.LeavePayrollLocked);
	}

	internal async Task EnsureEditableUnderFenceAsync(IEnumerable<(Guid EmployeeId, DateOnly AttendanceDate)> attendance)
	{
		var rows = attendance.ToList();
		if (rows.Count == 0) return;
		await EnsurePayrollEditableAsync(rows, HRErrorCodes.AttendancePayrollLocked);
		var dates = rows.Select(row => row.AttendanceDate).Distinct().Order().ToArray();
		foreach (var date in dates)
			TakeAttendanceDateParser.EnsureNonFuture(date, clock.Now);

		if (await dayLocks.AnyAsync(x => Enumerable.Contains(dates, x.LockDate)))
			throw new BusinessException(HRErrorCodes.TakeAttendanceDayLocked);

		var first = dates[0];
		var last = dates[^1];
		var ranges = await asyncExecuter.ToListAsync((await holidays.GetQueryableAsync())
			.Where(x => x.StartDate <= last && x.EndDate >= first)
			.OrderBy(x => x.StartDate)
			.Select(x => new { x.StartDate, x.EndDate, x.HolidayName }));
		foreach (var holiday in ranges)
		{
			var index = Array.BinarySearch(dates, holiday.StartDate);
			if (index < 0) index = ~index;
			if (index < dates.Length && dates[index] <= holiday.EndDate)
				throw new BusinessException(HRErrorCodes.TakeAttendanceHolidayNotAllowed)
					.WithData("attendanceDate", dates[index]).WithData("holidayName", holiday.HolidayName);
		}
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
