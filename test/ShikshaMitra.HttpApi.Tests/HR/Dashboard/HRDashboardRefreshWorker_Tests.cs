using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NSubstitute;
using ShikshaMitra.BackgroundWorkers;
using ShikshaMitra.Infrastructure.Traits;
using Shouldly;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.BackgroundWorkers;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.TenantManagement;
using Volo.Abp.Threading;
using Volo.Abp.Timing;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.HR.Dashboard;

[TestModule(TestTraits.Modules.HR)]
public class HRDashboardRefreshWorker_Tests
{
	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task First_Tenant_Queue_Error_Should_Not_Starve_Second_Tenant()
	{
		var now = new DateTime(2026, 12, 14, 1, 0, 0, DateTimeKind.Utc);
		var clock = Substitute.For<IClock>();
		clock.Now.Returns(_ => now);
		clock.Kind.Returns(DateTimeKind.Utc);
		clock.Normalize(Arg.Any<DateTime>()).Returns(call => call.Arg<DateTime>());

		var attempts = new List<HrDashboardPreviewRefreshJobArgs>();
		var failFirstTenant = true;
		var jobs = Substitute.For<IBackgroundJobManager>();
		jobs.EnqueueAsync(Arg.Any<HrDashboardPreviewRefreshJobArgs>(), Arg.Any<BackgroundJobPriority>(), Arg.Any<TimeSpan?>())
			.Returns(call =>
			{
				var args = call.Arg<HrDashboardPreviewRefreshJobArgs>();
				attempts.Add(args);
				return failFirstTenant && args.TenantId == attempts[0].TenantId
					? Task.FromException<string>(new InvalidOperationException("Synthetic queue unavailable for the first school"))
					: Task.FromResult("queued");
			});

		using var factory = new UnseededDashboardHost();
		using var configuredFactory = factory.WithWebHostBuilder(builder =>
			builder.ConfigureTestServices(services =>
			{
				services.Replace(ServiceDescriptor.Singleton(clock));
				services.Replace(ServiceDescriptor.Singleton(jobs));
			}));
		using var scope = configuredFactory.Services.CreateScope();
		var provider = scope.ServiceProvider;
		var uowManager = provider.GetRequiredService<IUnitOfWorkManager>();
		var tenants = provider.GetRequiredService<ITenantRepository>();
		var manager = provider.GetRequiredService<TenantManager>();
		Guid[] tenantIds;
		using (var uow = uowManager.Begin(requiresNew: true, isTransactional: true))
		{
			var first = await manager.CreateAsync("Dashboard-First-Synthetic-School");
			var second = await manager.CreateAsync("Dashboard-Second-Synthetic-School");
			await tenants.InsertAsync(first, autoSave: true);
			await tenants.InsertAsync(second, autoSave: true);
			tenantIds = [first.Id, second.Id];
			await uow.CompleteAsync();
		}

		var worker = new DashboardWorkerProbe(provider.GetRequiredService<AbpAsyncTimer>(),
			provider.GetRequiredService<IServiceScopeFactory>());
		await worker.TickAsync(provider);

		attempts.ShouldNotBeEmpty();
		tenantIds.ShouldContain(attempts[0].TenantId!.Value);
		var healthyTenant = tenantIds.Single(id => id != attempts[0].TenantId);
		attempts.Where(x => x.TenantId == healthyTenant).Select(x => x.DashboardKey).Order()
			.ShouldBe(new[] { HrDashboardKeys.Attendance, HrDashboardKeys.Payroll });

		var failedRun = await ReadRunAsync(provider);
		failedRun.Status.ShouldBe(HrDashboardRefreshRunStatus.Failed);
		failedRun.TenantCount.ShouldBe(1);
		failedRun.LastError.ShouldBe("Could not queue HR dashboard refreshes for 1 of 2 tenants.");

		failFirstTenant = false;
		now = now.AddHours(1);
		attempts.Clear();
		await worker.TickAsync(provider);
		attempts.Count.ShouldBe(4);
		attempts.Select(x => x.TenantId!.Value).Distinct().Order().ShouldBe(tenantIds.Order());
		var completedRun = await ReadRunAsync(provider);
		completedRun.Id.ShouldBe(failedRun.Id);
		completedRun.Status.ShouldBe(HrDashboardRefreshRunStatus.Completed);
		completedRun.TenantCount.ShouldBe(2);
		completedRun.LastError.ShouldBeNull();

		attempts.Clear();
		await worker.TickAsync(provider);
		attempts.ShouldBeEmpty();
	}

	private static async Task<HrDashboardRefreshRun> ReadRunAsync(IServiceProvider provider)
	{
		var uowManager = provider.GetRequiredService<IUnitOfWorkManager>();
		using var uow = uowManager.Begin(requiresNew: true, isTransactional: false);
		var runs = provider.GetRequiredService<IRepository<HrDashboardRefreshRun, Guid>>();
		var run = await runs.GetAsync(x => x.RunKey == "hr-dashboard-daily:2026-12-14");
		await uow.CompleteAsync();
		return run;
	}

	private sealed class UnseededDashboardHost : ShikshaMitraApiTestFactory
	{
		protected override bool InitializeTestData => false;
	}

	private sealed class DashboardWorkerProbe(AbpAsyncTimer timer, IServiceScopeFactory scopeFactory)
		: HrDashboardPreviewRefreshWorker(timer, scopeFactory)
	{
		public Task TickAsync(IServiceProvider provider) => DoWorkAsync(new PeriodicBackgroundWorkerContext(provider));
	}
}
