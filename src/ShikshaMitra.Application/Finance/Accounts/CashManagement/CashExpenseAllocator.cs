using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.Finance.Accounts.Incomes;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Finance.Accounts.CashManagement;

public sealed class CashExpenseAllocator(
	IRepository<CashCollection, Guid> sources,
	ICashCollectionLock sourceLock,
	FinanceScopeAccessService scope,
	IAsyncQueryableExecuter queries,
	ICurrentTenant tenant) : ITransientDependency
{
	// The caller owns the transaction and acquires the academic-year lock before allocating.
	internal async Task AllocateAsync(Transaction expense, DateTimeOffset paymentDate, bool useFundingPayer)
	{
		var candidates = (await GetCandidatesAsync(expense.AcademicYearId, paymentDate))
			.OrderBy(source => source.CollectedAt).ThenBy(source => source.Id);
		var remaining = expense.Amount;
		var allocations = new List<CashExpenseAllocation>();
		foreach (var candidate in candidates)
		{
			if (remaining == 0m) break;
			await sourceLock.AcquireAsync(candidate.Id);
			using var tracking = sources.EnableTracking();
			var cash = await queries.FirstAsync((await sources.WithDetailsAsync(source => source.Expenses))
				.Where(source => source.Id == candidate.Id && source.TenantId == tenant.Id &&
					source.AcademicYearId == expense.AcademicYearId));
			var amount = Math.Min(remaining, cash.RemainingAmount);
			if (amount <= 0m) continue;

			// A split expense has an immutable allocation ID per source and one register transaction.
			var allocationId = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"{expense.Id:N}:{cash.Id:N}"))[..16]);
			cash.SpendAvailable(allocationId, expense.Name, amount, paymentDate);
			cash.ExtraProperties["ExpenseTransaction:" + allocationId.ToString("N")] = expense.Id.ToString();
			allocations.Add(new CashExpenseAllocation(cash.Id, allocationId, amount));
			if (!expense.CashCollectionId.HasValue)
				expense.LinkCashCollection(cash.Id,
					studentId: useFundingPayer ? cash.StudentId : expense.StudentId,
					financeFeeAccountId: useFundingPayer ? cash.FinanceFeeAccountId : expense.FinanceFeeAccountId,
					employeeId: expense.EmployeeId);
			await sources.UpdateAsync(cash, autoSave: true);
			remaining -= amount;
		}
		if (remaining > 0m)
			throw new BusinessException(CashManagementErrorCodes.InsufficientCash)
				.WithData("RequestedAmount", expense.Amount).WithData("AvailableCash", expense.Amount - remaining);

		expense.ExtraProperties["CashAllocations"] = JsonSerializer.Serialize(allocations);
	}
	internal async Task<decimal> GetAvailableAsync(Guid academicYearId, DateTimeOffset paymentDate) =>
		(await GetCandidatesAsync(academicYearId, paymentDate)).Sum(source => source.Available);

	private async Task<IEnumerable<CashSourceBalance>> GetCandidatesAsync(Guid academicYearId, DateTimeOffset paymentDate)
	{
		var students = await scope.GetScopedStudentIdsQueryAsync();
		var accounts = await scope.GetScopedFeeAccountIdsQueryAsync();
		var manual = await scope.IsAcademicContextAccessibleAsync(academicYearId, null, null, null, null);
		var sourcesWithCash = await queries.ToListAsync((await sources.GetQueryableAsync())
			.Where(source => source.TenantId == tenant.Id && source.AcademicYearId == academicYearId &&
				source.Amount > source.SpentAmount + source.DepositedAmount + source.InTransitAmount &&
				(source.FinanceFeeAccountId.HasValue ? accounts.Contains(source.FinanceFeeAccountId.Value) :
					source.StudentId.HasValue ? students.Contains(source.StudentId.Value) : manual))
			.Select(source => new CashSourceBalance(source.Id, source.CollectedAt,
				source.Amount - source.SpentAmount - source.DepositedAmount - source.InTransitAmount)));
		return sourcesWithCash.Where(source => source.CollectedAt <= paymentDate);
	}

	private sealed record CashSourceBalance(Guid Id, DateTimeOffset CollectedAt, decimal Available);
}

internal sealed record CashExpenseAllocation(Guid SourceId, Guid AllocationId, decimal Amount);
