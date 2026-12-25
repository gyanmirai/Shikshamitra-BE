using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.AttendanceAndLeaves.AttendanceRegister;
using ShikshaMitra.HR.Calendar.Holidays;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.SalarySlips;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.TenantSettings.EducationBoards;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public partial class AttendanceRegisterLookupReader(
	IRepository<EducationMediumStage, Guid> mediumStageRepository,
	IStaffAttendanceDayLockRepository staffAttendanceDayLockRepository,
	IRepository<SalarySlip, Guid> salarySlipRepository,
	IRepository<PayrollRunItemSnapshot, Guid> payrollRunItemSnapshotRepository,
	IRepository<Holiday, Guid> holidayRepository,
	IRepository<WorkCalendarHoliday, Guid> workCalendarHolidayRepository,
	HrAttendanceWorkCalendarResolver attendanceWorkCalendarResolver,
	StaffHolidayReader staffHolidays,
	IRepository<Employee, Guid> employeeRepository,
	IAsyncQueryableExecuter asyncExecuter)
	: ITransientDependency
{
	internal async Task<PayrollLockInfo> ResolvePayrollLockAsync(Guid employeeId, string monthYear)
	{
		var lookup = await BuildLockLookupAsync([new RegisterProjection
		{
			EmployeeId = employeeId,
			AttendanceDate = AttendanceRegisterProjection.ParseMonthDate(monthYear)
		}]);

		return lookup.GetValueOrDefault((employeeId, monthYear), new PayrollLockInfo(false, null));
	}

	internal async Task<Dictionary<(Guid EmployeeId, string MonthYear), PayrollLockInfo>> BuildLockLookupAsync(
		List<RegisterProjection> rows) =>
		(await ReadLocksAsync(rows.Select(x =>
			(x.EmployeeId, x.PayrollMonth ?? AttendanceRegisterProjection.ToMonthYear(x.AttendanceDate))))).Payroll;

	internal async Task<Dictionary<(Guid EmployeeId, string MonthYear), PayrollLockInfo>> BuildLockLookupAsync(
		IEnumerable<(Guid EmployeeId, DateOnly AttendanceDate)> attendance) =>
		(await ReadWriteLocksAsync(attendance, [])).Payroll;

	internal Task<(Dictionary<(Guid EmployeeId, string MonthYear), PayrollLockInfo> Payroll, bool DayLocked)>
		ReadWriteLocksAsync(IEnumerable<(Guid EmployeeId, DateOnly AttendanceDate)> attendance, DateOnly[] dates) =>
		ReadLocksAsync(attendance.Select(x => (x.EmployeeId, AttendanceRegisterProjection.ToMonthYear(x.AttendanceDate))), dates);

	private enum LockSource { Slip, Snapshot, Day }

	private async Task<(Dictionary<(Guid EmployeeId, string MonthYear), PayrollLockInfo> Payroll, bool DayLocked)>
		ReadLocksAsync(IEnumerable<(Guid EmployeeId, string MonthYear)> attendance, DateOnly[]? dates = null)
	{
		var keys = attendance.Distinct().ToList();
		var result = keys.ToDictionary(x => x, _ => new PayrollLockInfo(false, null));
		if (keys.Count == 0) return (result, false);

		var employeeIds = keys.Select(x => x.EmployeeId).Distinct().ToList();
		var months = keys.Select(x => x.MonthYear).Distinct().ToList();
		var slipQuery = await salarySlipRepository.GetQueryableAsync();
		var snapshotQuery = await payrollRunItemSnapshotRepository.GetQueryableAsync();

		var finalizedSlips = slipQuery.Where(x =>
				employeeIds.Contains(x.EmployeeId) &&
				months.Contains(x.MonthYear) &&
				(x.Status == SalarySlipStatus.Finalized || x.Status == SalarySlipStatus.Paid))
			.Select(x => new { Key = x.EmployeeId, x.MonthYear, Source = LockSource.Slip });
		var lockedSnapshots = snapshotQuery.Where(x =>
				employeeIds.Contains(x.EmployeeId) &&
				months.Contains(x.MonthYear) &&
				x.IsLocked)
			.Select(x => new { Key = x.EmployeeId, x.MonthYear, Source = LockSource.Snapshot });
		var query = finalizedSlips.Concat(lockedSnapshots);
		if (dates is { Length: > 0 })
		{
			// A day lock blocks the entire submission, independently of employee and payroll month.
			var days = await staffAttendanceDayLockRepository.GetQueryableAsync();
			query = query.Concat(days.Where(x => Enumerable.Contains(dates, x.LockDate))
				.OrderBy(x => x.LockDate).Take(1)
				.Select(x => new { Key = x.Id, MonthYear = string.Empty, Source = LockSource.Day }));
		}

		var dayLocked = false;
		foreach (var row in await asyncExecuter.ToListAsync(query))
		{
			if (row.Source == LockSource.Day)
			{
				dayLocked = true;
				continue;
			}
			var key = (row.Key, row.MonthYear);
			// A locked snapshot takes priority even if UNION ALL returns the slip last.
			if (result.TryGetValue(key, out var current) && (row.Source == LockSource.Snapshot || !current.IsLocked))
				result[key] = new PayrollLockInfo(true, row.Source == LockSource.Snapshot
					? $"Payroll locked for {row.MonthYear}."
					: $"Payroll finalized for {row.MonthYear}.");
		}

		return (result, dayLocked);
	}

	internal async Task<Dictionary<Guid, string>> BuildStageNameLookupAsync(IEnumerable<Guid> stageIds)
	{
		var ids = stageIds.Distinct().ToList();
		if (ids.Count == 0)
		{
			return new Dictionary<Guid, string>();
		}

		var query = await mediumStageRepository.GetQueryableAsync();
		return (await asyncExecuter.ToListAsync(query.Where(stage => ids.Contains(stage.Id))
			.Select(stage => new { stage.Id, stage.Name }))).ToDictionary(stage => stage.Id, stage => stage.Name);
	}

	internal async Task<HashSet<DateOnly>> BuildDayLockLookupAsync(IEnumerable<DateOnly> dates)
	{
		var requestedDates = dates.Distinct().ToArray();
		if (requestedDates.Length == 0)
		{
			return [];
		}

		var query = await staffAttendanceDayLockRepository.GetQueryableAsync();
		var lockedDates = await asyncExecuter.ToListAsync(query
			.Where(x => Enumerable.Contains(requestedDates, x.LockDate))
			.Select(x => x.LockDate));
		return lockedDates.ToHashSet();
	}
}
