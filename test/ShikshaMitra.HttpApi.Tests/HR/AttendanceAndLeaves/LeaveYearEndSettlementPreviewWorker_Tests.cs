using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NSubstitute;
using ShikshaMitra.BackgroundWorkers;
using ShikshaMitra.HR.AttendanceAndLeaves.YearEndSettlements;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.Infrastructure.Traits;
using ShikshaMitra.Settings;
using ShikshaMitra.TenantSettings.AcademicSetups;
using ShikshaMitra.TenantSettings.AcademicYears;
using Shouldly;
using Volo.Abp.BackgroundWorkers;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.SettingManagement;
using Volo.Abp.TenantManagement;
using Volo.Abp.Threading;
using Volo.Abp.Timing;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

[TestModule(TestTraits.Modules.HR)]
public class LeaveYearEndSettlementPreviewWorker_Tests
{
	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Failed_first_preview_should_not_starve_other_years_or_schools_and_should_recover()
	{
		var now = new DateTime(2023, 3, 31, 18, 30, 0, DateTimeKind.Utc);
		var clock = Substitute.For<IClock>();
		clock.Now.Returns(_ => now);
		clock.Kind.Returns(DateTimeKind.Utc);
		clock.Normalize(Arg.Any<DateTime>()).Returns(call => call.Arg<DateTime>());
		var fence = Substitute.For<IPayrollInputRevisionStore>();
		var attempts = 0;
		fence.LockAsync().Returns(_ => ++attempts == 1
			? Task.FromException<Guid>(new InvalidOperationException("Synthetic lock timeout"))
			: Task.FromResult(Guid.NewGuid()));

		using var factory = new EmptyHost();
		using var host = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
		{
			services.Replace(ServiceDescriptor.Singleton(clock));
			services.Replace(ServiceDescriptor.Singleton(fence));
		}));
		using var scope = host.Services.CreateScope();
		var provider = scope.ServiceProvider;
		var units = provider.GetRequiredService<IUnitOfWorkManager>();
		var current = provider.GetRequiredService<ICurrentTenant>();
		var tenants = provider.GetRequiredService<ITenantRepository>();
		var manager = provider.GetRequiredService<TenantManager>();
		var years = provider.GetRequiredService<IAcademicYearRepository>();
		var yearManager = provider.GetRequiredService<AcademicYearManager>();
		var expected = new Dictionary<Guid, List<Guid>>();
		var nextYears = new Dictionary<Guid, Guid>();
		foreach (var name in new[] { "First-Synthetic-School", "Second-Synthetic-School" })
		{
			using var setup = units.Begin(requiresNew: true, isTransactional: true);
			var school = await manager.CreateAsync(name);
			await tenants.InsertAsync(school, autoSave: true);
			using var tenant = current.Change(school.Id);
			expected[school.Id] = [];
			foreach (var year in new[] { 2022, 2023, 2024 })
			{
				var end = new DateTime(year, 3, 31, 0, 0, 0, DateTimeKind.Utc);
				var academicYear = await yearManager.CreateAsync($"Year {year}", end.AddYears(-1).AddDays(1), end);
				await years.InsertAsync(academicYear, autoSave: true);
				if (year <= 2023) expected[school.Id].Add(academicYear.Id);
				else nextYears[school.Id] = academicYear.Id;
			}
			await setup.CompleteAsync();
		}

		var worker = new Probe(provider.GetRequiredService<AbpAsyncTimer>(), provider.GetRequiredService<IServiceScopeFactory>());
		await worker.TickAsync(provider);
		attempts.ShouldBe(4);
		await CheckDraftsAsync(3);
		await worker.TickAsync(provider);
		await CheckDraftsAsync(4);
		// Only the school with a valid local date can start the next draft.
		now = now.AddYears(1);
		var firstSchool = expected.Keys.First();
		var secondSchool = expected.Keys.Last();
		using (var invalidZone = units.Begin(requiresNew: true, isTransactional: true))
		{
			await provider.GetRequiredService<ISettingManager>().SetForTenantAsync(firstSchool,
				ShikshaMitraSettingDefinitionProvider.HrReportingTimeZone, "Invalid/Synthetic", forceToSet: true);
			await invalidZone.CompleteAsync();
		}
		expected[secondSchool].Add(nextYears[secondSchool]);
		await worker.TickAsync(provider);
		await CheckDraftsAsync(5);
		current.Id.ShouldBeNull();

		async Task CheckDraftsAsync(int expectedTotal)
		{
			var runs = provider.GetRequiredService<IRepository<LeaveYearEndSettlementRun, Guid>>();
			var count = 0;
			foreach (var (schoolId, eligible) in expected)
			{
				using var school = current.Change(schoolId);
				using var read = units.Begin(requiresNew: true, isTransactional: false);
				var drafts = await runs.GetListAsync();
				drafts.ShouldNotBeEmpty();
				drafts.Select(x => x.AcademicYearId).Distinct().Count().ShouldBe(drafts.Count);
				drafts.ShouldAllBe(x => x.TenantId == schoolId && eligible.Contains(x.AcademicYearId));
				count += drafts.Count;
				await read.CompleteAsync();
			}
			count.ShouldBe(expectedTotal);
		}
	}

	private sealed class EmptyHost : ShikshaMitraApiTestFactory
	{
		protected override bool InitializeTestData => false;
	}

	private sealed class Probe(AbpAsyncTimer timer, IServiceScopeFactory scopeFactory)
		: LeaveYearEndSettlementPreviewWorker(timer, scopeFactory)
	{
		public Task TickAsync(IServiceProvider provider) => DoWorkAsync(new PeriodicBackgroundWorkerContext(provider));
	}
}
