using System;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.BackgroundWorkers;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.Infrastructure.Auth;
using Shouldly;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.MultiTenancy;
using Volo.Abp.TenantManagement;
using Volo.Abp.Uow;
using Xunit.Abstractions;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public partial class AttendanceMailPostgres_Tests
{
	private sealed partial class Scenario
	{
		private async Task CheckUnreachableRecipientsAsync(DateOnly date, Guid rule, DeliveryFactory factory, ITestOutputHelper output)
		{
			await ChangeFixtureAsync(db =>
			{
				var first = DateTime.UtcNow.AddMinutes(-20);
				for (var i = 0; i < 100; i++)
					db.NotificationInfos.Add(NotificationInfo.Queue(Guid.Parse(TestAuthHandler.TestTenantId), Guid.NewGuid(),
						rule, date, EmployeeAttendanceStatusType.Present, "Unreachable", first.AddSeconds(i)));
				return Task.CompletedTask;
			});
			var before = factory.Barrier.ReadCounts.Selects;
			var started = Stopwatch.GetTimestamp();
			await RunAsync();
			var reads = factory.Barrier.ReadCounts.Selects - before;
			output.WriteLine($"Unreachable recipients n=100 elapsed={Stopwatch.GetElapsedTime(started).TotalMilliseconds:F1}ms selects={reads}");
			await ChangeFixtureAsync(async db =>
				(await db.NotificationInfos.CountAsync(n => n.ReceiverName == "Unreachable" && n.DeliveryStatus == "CANCELLED"))
				.ShouldBe(100));
			reads.ShouldBeLessThan(150);
		}

		private async Task CheckSchoolCursorAsync(DateOnly date)
		{
			using var scope = Factory.Services.CreateScope();
			var services = scope.ServiceProvider;
			var units = services.GetRequiredService<IUnitOfWorkManager>();
			var contexts = services.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>();
			var first = DateTime.UtcNow.AddHours(-2);
			// Expired claims require no eligible recipient. The first hundred schools retain
			// work, so a worker that restarts at the same school cannot reach the last one.
			using var hostScope = services.GetRequiredService<ICurrentTenant>().Change(null);
			using (var write = units.Begin(requiresNew: true))
			{
				var db = await contexts.GetDbContextAsync();
				for (var i = 1; i <= 101; i++)
				{
					var school = Guid.Parse($"40000000-0000-0000-0000-{i:000000000000}");
					for (var j = 0; j < 2; j++)
					{
						var row = NotificationInfo.Queue(school, Guid.NewGuid(), Guid.NewGuid(), date,
							EmployeeAttendanceStatusType.Present, "Cursor", first);
						row.TryClaim(first, true).ShouldBeTrue();
						db.NotificationInfos.Add(row);
					}
				}
				await write.CompleteAsync();
			}
			var pass = await AttendanceMailWorker.RunOnceAsync(services, default);
			pass.Busy.ShouldBeTrue();
			pass.AfterSchool.ShouldNotBeNull();
			var tail = await AttendanceMailWorker.RunOnceAsync(services, default, pass.AfterSchool);
			tail.AfterSchool.ShouldBeNull();
			using var read = units.Begin(requiresNew: true);
			var context = await contexts.GetDbContextAsync();
			var settled = await context.NotificationInfos.IgnoreQueryFilters()
				.Where(x => x.ReceiverName == "Cursor" && x.DeliveryStatus == "UNCERTAIN")
				.Select(x => x.TenantId).Distinct().CountAsync();
			settled.ShouldBe(101);
			await read.CompleteAsync();
		}

		private async Task CheckBacklogAsync(IServiceProvider second, DateOnly date, ITestOutputHelper output)
		{
			using var scope = Factory.Services.CreateScope();
			var services = scope.ServiceProvider;
			var tenant = services.GetRequiredService<ICurrentTenant>();
			var units = services.GetRequiredService<IUnitOfWorkManager>();
			var contexts = services.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>();
			Guid other;
			using (tenant.Change(null))
			using (var host = units.Begin(requiresNew: true))
			{
				var school = await services.GetRequiredService<TenantManager>().CreateAsync($"Attendance-{Guid.NewGuid():N}");
				await services.GetRequiredService<ITenantRepository>().InsertAsync(school, autoSave: true);
				other = school.Id;
				await host.CompleteAsync();
			}

			// A backlog of withdrawn rules in one school must not postpone another school's valid email.
			var first = DateTime.UtcNow.AddMinutes(-30);
			var withdrawn = Guid.NewGuid();
			using (tenant.Change(other))
			using (var write = units.Begin(requiresNew: true))
			{
				var db = await contexts.GetDbContextAsync();
				for (var i = 0; i < 500; i++)
					db.NotificationInfos.Add(NotificationInfo.Queue(other, Guid.NewGuid(), withdrawn, date,
						EmployeeAttendanceStatusType.Present, "Synthetic", first.AddSeconds(i)));
				var stale = NotificationInfo.Queue(other, Guid.NewGuid(), withdrawn, date,
					EmployeeAttendanceStatusType.Present, "Interrupted", first.AddHours(-1));
				stale.TryClaim(first.AddHours(-1), true).ShouldBeTrue();
				db.NotificationInfos.Add(stale);
				await write.CompleteAsync();
			}

			var watch = Stopwatch.StartNew();
			await Task.WhenAll(RunAsync(), RunAsync(second));
			watch.Stop();
			using (tenant.Change(other))
			using (var read = units.Begin(requiresNew: true))
			{
				var db = await contexts.GetDbContextAsync();
				var queue = db.NotificationInfos.Where(n => n.TenantId == other);
				var remaining = await queue.CountAsync(n => n.DueAt != null);
				var oldest = await queue.MinAsync(n => n.DueAt);
				output.WriteLine($"Two workers in {watch.ElapsedMilliseconds} ms. Backlog cleared {501 - remaining}/501. Oldest advanced {(oldest - first)?.TotalSeconds}s.");
				(await FindAsync(date)).DeliveryStatus.ShouldBe("ACCEPTED");
				(await queue.CountAsync(n => n.DeliveryStatus == "UNCERTAIN")).ShouldBe(1);
				(await queue.CountAsync(n => n.DeliveryStatus == "ACCEPTED")).ShouldBe(0);
				remaining.ShouldBeInRange(300, 321);
				oldest.ShouldNotBeNull().ShouldBeGreaterThan(first.AddSeconds(175));
				await read.CompleteAsync();
			}
		}
	}
}
