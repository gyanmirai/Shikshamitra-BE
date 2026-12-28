using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Guids;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

public class PayrollSnapshotLockProvider(
	IPayrollMonthLockStore payrollMonthLockStore,
	IServiceScopeFactory serviceScopeFactory,
	ICurrentTenant currentTenant,
	IGuidGenerator guidGenerator,
	IUnitOfWorkManager unitOfWorkManager) : ITransientDependency
{
	private static readonly TimeSpan LeaseDuration = TimeSpan.FromMinutes(15);
	private static readonly TimeSpan AcquireTimeout = TimeSpan.FromSeconds(30);
	private static readonly TimeSpan InitialRetryDelay = TimeSpan.FromMilliseconds(100);
	private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromSeconds(1);

	public Task<T> WithMonthLockAsync<T>(string monthYear, Func<Task<T>> action) =>
		WithMonthLockAsync(monthYear, _ => action());

	public async Task<T> WithMonthLockAsync<T>(string monthYear, Func<Func<Task>, Task<T>> action)
	{
		var ownerId = guidGenerator.Create();
		var tenantId = currentTenant.Id;
		await AcquireAsync(monthYear, tenantId, ownerId);
		using var cancellation = new CancellationTokenSource();
		Exception? renewalFailure = null;
		async Task CheckLeaseAsync()
		{
			var failure = Volatile.Read(ref renewalFailure);
			if (failure != null) throw new BusinessException(HRErrorCodes.PayrollPreviewStale, innerException: failure);
			await RenewAsync(monthYear, tenantId, ownerId);
		}
		async Task RenewLoopAsync()
		{
			try
			{
				using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
				while (await timer.WaitForNextTickAsync(cancellation.Token)) await RenewAsync(monthYear, tenantId, ownerId);
			}
			catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
			catch (Exception ex) { Volatile.Write(ref renewalFailure, ex); }
		}
		var renewal = RenewLoopAsync();
		try
		{
			return await action(CheckLeaseAsync);
		}
		finally
		{
			await cancellation.CancelAsync();
			await renewal;
			await ReleaseAsync(monthYear, tenantId, ownerId);
		}
	}

	private async Task AcquireAsync(string monthYear, Guid? tenantId, Guid ownerId)
	{
		var startedAt = Stopwatch.GetTimestamp();
		var delay = InitialRetryDelay;

		while (true)
		{
			if (await TryAcquireOnceAsync(monthYear, tenantId, ownerId))
			{
				return;
			}

			var remaining = AcquireTimeout - Stopwatch.GetElapsedTime(startedAt);
			if (remaining <= TimeSpan.Zero)
			{
				break;
			}

			var jitterMs = Random.Shared.Next(0, 50);
			var sleep = delay + TimeSpan.FromMilliseconds(jitterMs);
			if (sleep > remaining)
			{
				sleep = remaining;
			}

			await Task.Delay(sleep);
			delay = TimeSpan.FromMilliseconds(Math.Min(delay.TotalMilliseconds * 2, MaxRetryDelay.TotalMilliseconds));
		}

		throw new BusinessException(HRErrorCodes.PayrollMonthLockBusy)
			.WithData("month", monthYear);
	}

	private async Task<bool> TryAcquireOnceAsync(string monthYear, Guid? tenantId, Guid ownerId)
	{
		using var uow = unitOfWorkManager.Begin(requiresNew: true, isTransactional: true);
		var acquired = await payrollMonthLockStore.TryAcquireAsync(tenantId, monthYear, ownerId, LeaseDuration);
		if (!acquired)
		{
			return false;
		}

		await uow.CompleteAsync();
		return true;
	}

	private async Task ReleaseAsync(string monthYear, Guid? tenantId, Guid ownerId)
	{
		using var scope = serviceScopeFactory.CreateScope();
		var scopedUnitOfWorkManager = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();
		var scopedLockStore = scope.ServiceProvider.GetRequiredService<IPayrollMonthLockStore>();

		using var uow = scopedUnitOfWorkManager.Begin(requiresNew: true, isTransactional: true);
		await scopedLockStore.ReleaseAsync(tenantId, monthYear, ownerId);
		await uow.CompleteAsync();
	}

	private async Task RenewAsync(string monthYear, Guid? tenantId, Guid ownerId)
	{
		using var scope = serviceScopeFactory.CreateScope();
		var manager = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();
		var lockStore = scope.ServiceProvider.GetRequiredService<IPayrollMonthLockStore>();

		using var uow = manager.Begin(requiresNew: true, isTransactional: true);
		var renewed = await lockStore.TryRenewAsync(tenantId, monthYear, ownerId, LeaseDuration);
		if (!renewed)
		{
			throw new BusinessException(HRErrorCodes.PayrollPreviewStale);
		}

		await uow.CompleteAsync();
	}
}
