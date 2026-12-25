using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Domain.Services;

namespace ShikshaMitra.HR.Payroll.Services;

public class PayrollApprovedLeaveResolver : DomainService
{
	private readonly IEmployeeLeaveRepository _employeeLeaveRepository;
	private readonly IRepository<EmployeeLeaveEarlyReturn, Guid> _earlyReturns;

	public PayrollApprovedLeaveResolver(IEmployeeLeaveRepository employeeLeaveRepository,
		IRepository<EmployeeLeaveEarlyReturn, Guid> earlyReturns)
	{
		_employeeLeaveRepository = employeeLeaveRepository;
		_earlyReturns = earlyReturns;
	}

	/// <summary>
	/// A locked month keeps leave days after an early return. Once their credit is approved,
	/// attendance entered in a payslip correction decides the pay for those days instead of the leave.
	/// </summary>
	public async Task<IReadOnlyDictionary<DateOnly, PayrollLeaveUnits>> ExcludeReturnedDaysAsync(Guid employeeId,
		IReadOnlyDictionary<DateOnly, PayrollLeaveUnits> leaveUnits, IReadOnlySet<DateOnly> attendanceDates)
	{
		if (!leaveUnits.Keys.Any(attendanceDates.Contains)) return leaveUnits;
		var returns = await _earlyReturns.GetListAsync(x => x.EmployeeId == employeeId && x.CreditStatus == LeaveCreditStatus.Approved);
		return returns.Count == 0 ? leaveUnits : leaveUnits.Where(day => !attendanceDates.Contains(day.Key) ||
			!returns.Any(x => day.Key >= x.ReturnDate && day.Key <= x.PreviousEndDate)).ToDictionary(day => day.Key, day => day.Value);
	}

	public async Task<Dictionary<Guid, IReadOnlyDictionary<DateOnly, PayrollLeaveUnits>>> ResolveLeaveUnitsByEmployeeAsync(
		IReadOnlyCollection<Guid> employeeIds,
		int year,
		int month,
		IReadOnlyDictionary<Guid, IReadOnlyDictionary<DateOnly, decimal>> workingUnitsByEmployee,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(workingUnitsByEmployee);

		if (employeeIds.Count == 0)
		{
			return new Dictionary<Guid, IReadOnlyDictionary<DateOnly, PayrollLeaveUnits>>();
		}

		var firstDay = new DateTime(year, month, 1);
		var lastDay = new DateTime(year, month, DateTime.DaysInMonth(year, month));
		var rangeStart = new DateTimeOffset(firstDay);
		var rangeEnd = new DateTimeOffset(lastDay.AddDays(1).AddTicks(-1));
		var approvedLeaves = await _employeeLeaveRepository.GetApprovedPayrollLeaveRowsAsync(
			employeeIds,
			rangeStart,
			rangeEnd,
			cancellationToken);

		var mutableResult = employeeIds.ToDictionary(
			id => id,
			_ => new Dictionary<DateOnly, PayrollLeaveUnits>());

		foreach (var leave in approvedLeaves)
		{
			if (!mutableResult.TryGetValue(leave.EmployeeId, out var map))
			{
				continue;
			}

			var paidType = leave.ApprovedPaidType ?? leave.PolicyPaidType;
			var overlapStart = leave.StartDate.Date > firstDay ? leave.StartDate.Date : firstDay;
			var overlapEnd = leave.EndDate.Date < lastDay ? leave.EndDate.Date : lastDay;
			for (var date = overlapStart; date <= overlapEnd; date = date.AddDays(1))
			{
				var workingUnit = ResolveWorkingUnit(
					workingUnitsByEmployee,
					leave.EmployeeId,
					DateOnly.FromDateTime(date));
				if (workingUnit <= 0m)
				{
					continue;
				}

				var unitsForDate = leave.HalfDay
					? Math.Min(0.5m, workingUnit)
					: workingUnit;
				var dateOnly = DateOnly.FromDateTime(date);
				var current = map.GetValueOrDefault(dateOnly, new PayrollLeaveUnits(0m, 0m));
				var type = paidType == LeavePaidType.Unpaid ? "UNPAID" : leave.PayrollCategory == "CL" ? "CL" : "PAID";
				var byType = current.ByType.ToDictionary(x => x.Key, x => x.Value);
				var remaining = 1m - (paidType == LeavePaidType.Paid ? current.PaidUnits : current.UnpaidUnits);
				byType[type] = byType.GetValueOrDefault(type) + Math.Min(Math.Max(remaining, 0m), unitsForDate);
				map[dateOnly] = paidType == LeavePaidType.Paid
					? new PayrollLeaveUnits(Math.Min(1m, current.PaidUnits + unitsForDate), current.UnpaidUnits) { ByType = byType }
					: new PayrollLeaveUnits(current.PaidUnits, Math.Min(1m, current.UnpaidUnits + unitsForDate)) { ByType = byType };
			}
		}

		return mutableResult.ToDictionary(
			x => x.Key,
			x => (IReadOnlyDictionary<DateOnly, PayrollLeaveUnits>)x.Value);
	}

	private static decimal ResolveWorkingUnit(
		IReadOnlyDictionary<Guid, IReadOnlyDictionary<DateOnly, decimal>> workingUnitsByEmployee,
		Guid employeeId,
		DateOnly date)
	{
		if (!workingUnitsByEmployee.TryGetValue(employeeId, out var workingUnitsByDate))
		{
			throw new InvalidOperationException($"Working units are required for staff {employeeId}.");
		}

		if (!workingUnitsByDate.TryGetValue(date, out var workingUnit))
		{
			throw new InvalidOperationException($"Working unit for staff {employeeId} on {date:yyyy-MM-dd} is required.");
		}

		return Math.Clamp(workingUnit, 0m, 1m);
	}
}
