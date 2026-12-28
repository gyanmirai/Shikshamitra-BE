using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using ShikshaMitra.TenantSettings.AcademicYears;
using Shouldly;
using Volo.Abp.Data;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public partial class AdmissionWorkflowRuntimeIntegration_Tests
{
	[Fact]
	public Task Cycle_scheduler_isolates_failed_school_and_retries_without_duplicate_history() => RunCertificationScenarioAsync(async () =>
	{
		var now = DateTime.UtcNow;
		var secondTenant = Guid.NewGuid();
		async Task<Guid> SeedAsync(Guid tenant, bool closing)
		{
			using var scope = _currentTenant.Change(tenant);
			return await WithUnitOfWorkAsync(async () =>
			{
				var year = new AcademicYear(Guid.NewGuid(), tenant, "Scheduled cycle test", now.Date.AddDays(-30), now.Date.AddDays(300));
				await GetRequiredService<IRepository<AcademicYear, Guid>>().InsertAsync(year, true);
				var cycle = new AdmissionCycle(Guid.NewGuid(), tenant, "Scheduled cycle", "SCHED", year.Id, now.Date.AddDays(-1), now.Date.AddDays(10));
				if (closing) cycle.Publish(null, now.AddHours(-2));
				cycle.SetSchedule(closing ? null : now.AddMinutes(-1), closing ? now.AddMinutes(-1) : null);
				await _cycleRepository.InsertAsync(cycle, true);
				return cycle.Id;
			});
		}
		var failing = await SeedAsync(TestTenantId, false);
		var other = await SeedAsync(secondTenant, true);
		var realHistory = GetRequiredService<IRepository<AdmissionCycleHistory, Guid>>();
		var fault = Substitute.For<IRepository<AdmissionCycleHistory, Guid>>();
		var failed = false;
		fault.InsertAsync(Arg.Any<AdmissionCycleHistory>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
			.Returns(call =>
			{
				var entry = call.Arg<AdmissionCycleHistory>();
				if (entry.AdmissionCycleId == failing && !failed)
				{
					failed = true;
					throw new InvalidOperationException("Injected history write failure");
				}
				return realHistory.InsertAsync(entry, call.Arg<bool>(), call.Arg<CancellationToken>());
			});
		var scheduler = new AdmissionCycleScheduleService(_cycleRepository, fault, GetRequiredService<IRepository<AcademicYear, Guid>>(),
			GetRequiredService<IDataFilter>(), GetRequiredService<ICurrentTenant>(), GetRequiredService<IUnitOfWorkManager>(),
			GetRequiredService<IAsyncQueryableExecuter>(), NullLogger<AdmissionCycleScheduleService>.Instance);
		async Task AssertAsync(Guid tenant, Guid id, AdmissionCycleStatus status, int historyCount)
		{
			using var scope = _currentTenant.Change(tenant);
			await WithUnitOfWorkAsync(async () =>
			{
				(await _cycleRepository.GetAsync(id)).Status.ShouldBe(status);
				(await realHistory.CountAsync(x => x.AdmissionCycleId == id)).ShouldBe(historyCount);
			});
		}
		await scheduler.ProcessDueAsync(now);
		failed.ShouldBeTrue();
		await AssertAsync(TestTenantId, failing, AdmissionCycleStatus.Draft, 0);
		await AssertAsync(secondTenant, other, AdmissionCycleStatus.Closed, 1);
		await scheduler.ProcessDueAsync(now);
		await scheduler.ProcessDueAsync(now);
		await AssertAsync(TestTenantId, failing, AdmissionCycleStatus.Published, 1);
		await AssertAsync(secondTenant, other, AdmissionCycleStatus.Closed, 1);
	});
}
