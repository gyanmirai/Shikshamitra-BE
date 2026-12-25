using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.AttendanceAndLeaves.YearEndSettlements;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.TenantSettings.AcademicYears;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

internal sealed record FinalSettlementLeave(Guid? AcademicYearId = null, decimal Available = 0m, decimal Pending = 0m,
	bool Encashable = false, bool YearClosed = false);

internal sealed record FinalSettlementNoticeRecord(int? AgreedDays, DateOnly? GivenOn, int? DaysShort);

/// <summary>Reads unused paid leave and recorded notice for a leaver on the last working day.</summary>
public class FinalSettlementEntitlementReader(
	HrPolicyResolver policies,
	IAcademicYearRepository academicYears,
	LeaveBalanceUnitService balances,
	LeaveCarryForwardBalanceReader carryForward,
	IRepository<EmployeeFinalSettlement, Guid> settlements,
	IRepository<StaffServiceBookEntry, Guid> serviceBook,
	IAsyncQueryableExecuter queries) : ITransientDependency
{
	/// <param name="currentId">The open settlement, whose own days do not reduce the balance.</param>
	internal async Task<FinalSettlementLeave> ReadLeaveAsync(Employee employee, DateOnly lastDay, Guid? currentId)
	{
		var date = lastDay.ToDateTime(TimeOnly.MinValue);
		var year = await queries.FirstOrDefaultAsync((await academicYears.GetQueryableAsync())
			.Where(x => x.StartDate <= date && x.EndDate >= date).OrderByDescending(x => x.StartDate));
		if (year == null) return new();

		LeavePolicy? policy;
		try
		{
			policy = (await policies.ResolveAsync(employee.Id, date, year.Id)).LeavePolicy;
		}
		catch (BusinessException error) when (error.Code is HRErrorCodes.DefaultLeavePolicyRequired or
			HRErrorCodes.LeavePolicyNotFound or HRErrorCodes.LeavePolicyInactive or HRErrorCodes.HrPolicyAssignmentAcademicYearMismatch)
		{
			return new(year.Id);
		}

		var rule = policy?.Rules.FirstOrDefault(x => x.IsActive && x.PaidType == LeavePaidType.Paid && !x.IsUnlimited);
		if (policy == null || rule == null) return new(year.Id);

		var annual = await carryForward.GetPaidSettlementAsync(employee.Id, year.Id);
		if (annual.IsClosed) return new(year.Id, YearClosed: true);
		var units = (await balances.GetBalanceUnitsByYearAndPaidTypeAsync(employee.Id, year.Id, [rule.PaidType]))
			.GetValueOrDefault(rule.PaidType);
		var accrued = LeaveAccrualCalculator.CalculateAccruedDays(policy, rule, year.StartDate, year.EndDate,
			employee.DateOfJoining, date) ?? 0m;
		var paid = await queries.SumAsync((await settlements.GetQueryableAsync()).Where(x => x.EmployeeId == employee.Id &&
			x.AcademicYearId == year.Id && !x.IsWithdrawn && x.Id != currentId), x => x.LeaveDays);
		var unused = accrued + annual.CarryIn - (units?.ApprovedDays ?? 0m) - paid;
		return new(year.Id, Math.Max(0m, Math.Round(unused, 2, MidpointRounding.AwayFromZero)),
			(units?.PendingDays ?? 0m) + (units?.PendingCreditDays ?? 0m), rule.Encashable);
	}

	internal async Task<FinalSettlementNoticeRecord> ReadNoticeAsync(Guid employeeId, DateOnly lastDay)
	{
		var entries = (await serviceBook.GetQueryableAsync()).Where(x => x.EmployeeId == employeeId);
		var current = await queries.ToListAsync(entries
			.Where(x => !x.Historical && (x.NoticeDays != null || x.Type == StaffServiceEventType.ExitNotice) &&
				x.EffectiveDate <= lastDay && !entries.Any(other => other.CorrectsEntryId == x.Id))
			.OrderByDescending(x => x.EffectiveDate).ThenByDescending(x => x.RecordedAt)
			.Select(x => new { x.Type, x.EffectiveDate, x.NoticeDays }));
		var agreed = current.FirstOrDefault(x => x.NoticeDays != null)?.NoticeDays;
		var given = current.FirstOrDefault(x => x.Type == StaffServiceEventType.ExitNotice)?.EffectiveDate;
		return new(agreed, given, agreed is { } days && given is { } date
			? Math.Max(0, days - (lastDay.DayNumber - date.DayNumber)) : null);
	}
}
