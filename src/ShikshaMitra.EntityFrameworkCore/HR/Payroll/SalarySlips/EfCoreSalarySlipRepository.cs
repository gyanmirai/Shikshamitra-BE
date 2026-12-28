using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ShikshaMitra.EntityFrameworkCore;
using Volo.Abp.Domain.Repositories.EntityFrameworkCore;
using Volo.Abp.EntityFrameworkCore;

namespace ShikshaMitra.HR.Payroll.SalarySlips;

public class EfCoreSalarySlipRepository
	: EfCoreRepository<ShikshaMitraDbContext, SalarySlip, Guid>,
	  ISalarySlipRepository
{
	public EfCoreSalarySlipRepository(
		IDbContextProvider<ShikshaMitraDbContext> dbContextProvider)
		: base(dbContextProvider)
	{
	}

	public async Task<SalarySlip?> GetByEmployeeAndMonthAsync(
		Guid employeeId,
		string monthYear,
		CancellationToken cancellationToken = default)
	{
		var dbSet = await GetDbSetAsync();

		return await dbSet
			.Where(x => x.EmployeeId == employeeId &&
			            x.MonthYear == monthYear)
			.FirstOrDefaultAsync(cancellationToken);
	}

	public async Task<bool> HasFinalizedSlipsForMonthAsync(
		string monthYear,
		CancellationToken cancellationToken = default)
	{
		var dbSet = await GetDbSetAsync();

		return await dbSet
			.AsNoTracking()
			.Where(x => x.MonthYear == monthYear &&
			            (x.Status == SalarySlipStatus.Finalized ||
			             x.Status == SalarySlipStatus.Paid))
			.AnyAsync(cancellationToken);
	}

	public async Task<List<IssuedSalarySummary>> GetIssuedSummariesAsync(
		string monthYear,
		IReadOnlyCollection<Guid> employeeIds,
		CancellationToken cancellationToken = default)
	{
		if (employeeIds.Count == 0) return [];
		var ids = employeeIds.ToArray();
		return await (await GetDbSetAsync())
			.Where(x => x.MonthYear == monthYear && Enumerable.Contains(ids, x.EmployeeId)
				&& (x.Status == SalarySlipStatus.Finalized || x.Status == SalarySlipStatus.Paid))
			.Select(x => new IssuedSalarySummary(x.EmployeeId, x.Status, x.NetSalary, x.ProcessedDate))
			.ToListAsync(cancellationToken);
	}

	public async Task<Dictionary<Guid, decimal>> GetIssuedEarningsAsync(
		IReadOnlyCollection<string> months,
		IReadOnlyCollection<Guid> employeeIds,
		CancellationToken cancellationToken = default)
	{
		if (months.Count == 0 || employeeIds.Count == 0) return [];
		return await (await GetIssuedQueryAsync(months, employeeIds))
			.GroupBy(x => x.EmployeeId)
			.Select(x => new { x.Key, Total = x.Sum(slip => slip.TotalEarning) })
			.ToDictionaryAsync(x => x.Key, x => x.Total, cancellationToken);
	}

	public async Task<ILookup<Guid, List<SalarySlipLineItem>>> GetIssuedDeductionsAsync(
		IReadOnlyCollection<string> months,
		IReadOnlyCollection<Guid> employeeIds,
		CancellationToken cancellationToken = default)
	{
		if (months.Count == 0 || employeeIds.Count == 0) return Enumerable.Empty<SalarySlip>().ToLookup(x => x.EmployeeId, x => x.Deductions);
		return (await (await GetIssuedQueryAsync(months, employeeIds))
			.Select(x => new { x.EmployeeId, x.Deductions })
			.ToListAsync(cancellationToken)).ToLookup(x => x.EmployeeId, x => x.Deductions);
	}

	private async Task<IQueryable<SalarySlip>> GetIssuedQueryAsync(IReadOnlyCollection<string> months, IReadOnlyCollection<Guid> employeeIds)
	{
		var (monthKeys, ids) = (months.ToArray(), employeeIds.ToArray());
		return (await GetDbSetAsync()).AsNoTracking()
			.Where(x => Enumerable.Contains(monthKeys, x.MonthYear) && Enumerable.Contains(ids, x.EmployeeId)
				&& (x.Status == SalarySlipStatus.Finalized || x.Status == SalarySlipStatus.Paid));
	}

	public async Task<(int FinalizedSlipCount, int DraftSlipCount)> GetStatusCountsByEmployeeIdsAsync(
		IReadOnlyCollection<Guid> employeeIds,
		string? monthYear = null,
		CancellationToken cancellationToken = default)
	{
		if (employeeIds.Count == 0)
		{
			return (0, 0);
		}

		var dbSet = await GetDbSetAsync();
		var ids = employeeIds.ToArray();
		var query = dbSet.Where(x => Enumerable.Contains(ids, x.EmployeeId));
		if (monthYear != null) query = query.Where(x => x.MonthYear == monthYear);

		var statusCounts = await query
			.GroupBy(x => x.Status)
			.Select(x => new { Status = x.Key, Count = x.Count() })
			.ToListAsync(cancellationToken);

		return (
			statusCounts
				.Where(x => x.Status is SalarySlipStatus.Finalized or SalarySlipStatus.Paid)
				.Sum(x => x.Count),
			statusCounts.FirstOrDefault(x => x.Status == SalarySlipStatus.Draft)?.Count ?? 0);
	}
}
