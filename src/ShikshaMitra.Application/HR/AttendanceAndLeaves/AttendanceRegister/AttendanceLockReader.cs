using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.AttendanceAndLeaves.AttendanceRegister;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.SalarySlips;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public class AttendanceLockReader(
	IStaffAttendanceDayLockRepository staffAttendanceDayLockRepository,
	IRepository<SalarySlip, Guid> salarySlipRepository,
	IRepository<PayrollRunItemSnapshot, Guid> payrollRunItemSnapshotRepository,
	IAsyncQueryableExecuter asyncExecuter) : ITransientDependency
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

	internal async Task<(Dictionary<(Guid EmployeeId, string MonthYear), PayrollLockInfo> Payroll, bool DayLocked)>
		ReadWriteLocksAsync(IEnumerable<(Guid EmployeeId, DateOnly AttendanceDate)> attendance, DateOnly[] dates)
	{
		var locks = await ReadLocksAsync(attendance.Select(x =>
			(x.EmployeeId, AttendanceRegisterProjection.ToMonthYear(x.AttendanceDate))), dates, firstDayOnly: true);
		return (locks.Payroll, locks.Days.Count != 0);
	}

	internal Task<(Dictionary<(Guid EmployeeId, string MonthYear), PayrollLockInfo> Payroll, HashSet<DateOnly> Days)>
		ReadRegisterLocksAsync(List<Guid> employeeIds, List<DateOnly> dates)
	{
		var months = dates.DistinctBy(date => (date.Year, date.Month)).Select(AttendanceRegisterProjection.ToMonthYear).ToArray();
		return ReadLocksAsync(employeeIds.SelectMany(id => months.Select(month => (id, month))), [.. dates]);
	}

	internal enum LockSource { Slip, Snapshot, Day }

	internal sealed class LockRow
	{
		public required Guid Key { get; init; }
		public required string MonthYear { get; init; }
		public required LockSource Source { get; init; }
		public DateOnly? Day { get; init; }
	}

	private async Task<(Dictionary<(Guid EmployeeId, string MonthYear), PayrollLockInfo> Payroll, HashSet<DateOnly> Days)>
		ReadLocksAsync(IEnumerable<(Guid EmployeeId, string MonthYear)> attendance, DateOnly[]? dates = null, bool firstDayOnly = false)
	{
		var keys = attendance.Distinct().ToList();
		var result = keys.ToDictionary(x => x, _ => new PayrollLockInfo(false, null));
		var lockedDates = new HashSet<DateOnly>();
		if (keys.Count == 0) return (result, lockedDates);

		var employeeIds = keys.Select(x => x.EmployeeId).Distinct().ToList();
		var months = keys.Select(x => x.MonthYear).Distinct().ToList();
		var slipQuery = await salarySlipRepository.GetQueryableAsync();
		var snapshotQuery = await payrollRunItemSnapshotRepository.GetQueryableAsync();

		var dayQuery = dates is { Length: > 0 } ? await staffAttendanceDayLockRepository.GetQueryableAsync() : null;
		var query = LockRows(slipQuery, snapshotQuery, dayQuery, employeeIds, months, dates, firstDayOnly);

		foreach (var row in await asyncExecuter.ToListAsync(query))
		{
			if (row.Source == LockSource.Day)
			{
				lockedDates.Add(row.Day!.Value);
				continue;
			}
			var key = (row.Key, row.MonthYear);
			// A locked snapshot takes priority even if UNION ALL returns the slip last.
			if (result.TryGetValue(key, out var current) && (row.Source == LockSource.Snapshot || !current.IsLocked))
				result[key] = new PayrollLockInfo(true, row.Source == LockSource.Snapshot
					? $"Payroll locked for {row.MonthYear}."
					: $"Payroll finalized for {row.MonthYear}.");
		}

		return (result, lockedDates);
	}

	internal static IQueryable<LockRow> LockRows(IQueryable<SalarySlip> slipQuery,
		IQueryable<PayrollRunItemSnapshot> snapshotQuery, IQueryable<StaffAttendanceDayLock>? dayQuery,
		List<Guid> employeeIds, List<string> months, DateOnly[]? dates, bool firstDayOnly)
	{
		var finalizedSlips = slipQuery.Where(x =>
				employeeIds.Contains(x.EmployeeId) &&
				months.Contains(x.MonthYear) &&
				(x.Status == SalarySlipStatus.Finalized || x.Status == SalarySlipStatus.Paid))
			.Select(x => new LockRow { Key = x.EmployeeId, MonthYear = x.MonthYear, Source = LockSource.Slip, Day = null });
		var lockedSnapshots = snapshotQuery.Where(x =>
				employeeIds.Contains(x.EmployeeId) &&
				months.Contains(x.MonthYear) &&
				x.IsLocked)
			.Select(x => new LockRow { Key = x.EmployeeId, MonthYear = x.MonthYear, Source = LockSource.Snapshot, Day = null });
		var query = finalizedSlips.Concat(lockedSnapshots);
		if (dayQuery != null && dates is { Length: > 0 })
		{
			// Any locked date blocks the entire submission. Register totals need every locked date.
			var days = dayQuery.Where(x => Enumerable.Contains(dates, x.LockDate));
			if (firstDayOnly) days = days.OrderBy(x => x.LockDate).Take(1);
			query = query.Concat(days.Select(x => new LockRow
				{ Key = x.Id, MonthYear = string.Empty, Source = LockSource.Day, Day = x.LockDate }));
		}
		return query;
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
