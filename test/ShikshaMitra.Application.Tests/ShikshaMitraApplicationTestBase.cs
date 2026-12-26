using System;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Volo.Abp.Modularity;
using Volo.Abp.Uow;

namespace ShikshaMitra;

public abstract class ShikshaMitraApplicationTestBase<TStartupModule> : ShikshaMitraTestBase<TStartupModule>
    where TStartupModule : IAbpModule
{
	/// <summary>
	/// The application test module never opens a transaction. Requests that change data do, so use ABP's real manager
	/// for work that depends on one.
	/// </summary>
	protected async Task<TResult> WithTransactionalUnitOfWorkAsync<TResult>(Func<Task<TResult>> action)
	{
		var manager = ActivatorUtilities.CreateInstance<UnitOfWorkManager>(ServiceProvider);
		using var unit = manager.Begin(new AbpUnitOfWorkOptions { IsTransactional = true }, requiresNew: true);
		var result = await action();
		await unit.CompleteAsync();
		return result;
	}

	protected Task WithTransactionalUnitOfWorkAsync(Func<Task> action) => WithTransactionalUnitOfWorkAsync(async () =>
	{
		await action();
		return true;
	});
}
