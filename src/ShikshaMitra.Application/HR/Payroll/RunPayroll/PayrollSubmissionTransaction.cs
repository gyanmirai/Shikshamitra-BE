using System;
using System.Data;
using System.Threading.Tasks;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

/// <summary>All submission commands hold the month lease and revision through a single repeatable-read commit.</summary>
public class PayrollSubmissionTransaction(
	PayrollSnapshotLockProvider monthLocks,
	IPayrollInputRevisionStore revisions,
	IUnitOfWorkManager units) : ITransientDependency
{
	internal async Task<T> UnderFenceAsync<T>(string period, Func<Guid, Task<T>> action) =>
		await monthLocks.WithMonthLockAsync(period, async checkLease =>
		{
			using var unit = units.Begin(new AbpUnitOfWorkOptions
			{ IsTransactional = true, IsolationLevel = IsolationLevel.RepeatableRead }, requiresNew: true);
			var revision = await revisions.LockMonthAsync(period);
			var result = await action(revision);
			await checkLease();
			await unit.CompleteAsync();
			return result;
		});
}
