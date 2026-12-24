using System;
using System.Diagnostics;
using System.Linq;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.HR.AttendanceAndLeaves.NotificationHistories;
using ShikshaMitra.HR.Payroll;
using ShikshaMitra.Infrastructure.Auth;
using Shouldly;
using Volo.Abp.Application.Dtos;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;
using Xunit.Abstractions;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public class AttendanceHistoryPostgres_Tests(ITestOutputHelper output)
{
	[PayrollPostgresFact]
	public async Task Read_school_backlog_oldest_first_and_find_rare_failures()
	{
		using var factory = new PayrollPostgresTestFactory();
		await new Scenario(factory, output).RunAsync();
	}

	private sealed class Scenario(PayrollPostgresTestFactory factory, ITestOutputHelper output)
		: ShikshaMitraApiTestBase(factory)
	{
		private static readonly DateTime Start = new(2026, 1, 1, 5, 0, 0, DateTimeKind.Utc);

		public async Task RunAsync()
		{
			await EnsureDefaultTestUserHasTenantWideScopeAsync();
			await SeedAsync(Guid.Parse(TestAuthHandler.TestTenantId), 10000, "Own");
			await SeedAsync(Guid.NewGuid(), 1000, "Other");
			Client.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
				ShikshaMitraSubmodulePermissions.HR.Notification.View);
			foreach (var status in new[] { "PENDING", "FAILED" })
			{
				var order = status == "PENDING" ? "asc" : "desc";
				async Task<double> ReadAsync(int skip)
				{
					var start = Stopwatch.GetTimestamp();
					var page = await Client.GetFromJsonAsync<PagedResultDto<NotificationInfoDto>>(
						$"/api/attendance/notifications?deliveryStatus={status}&sorting=NotificationTime%20{order}&skipCount={skip}&maxResultCount=10",
						JsonOptions);
					var elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
					page!.TotalCount.ShouldBe(status == "PENDING" ? 9900 : 100);
					page.Items.Count.ShouldBe(10);
					for (var i = 0; i < 10; i++)
					{
						var position = skip + i;
						var index = status == "PENDING" ? position + position / 99 + 1 : (99 - position) * 100;
						page.Items[i].ReceiverName.ShouldBe($"Own {index}");
						page.Items[i].DeliveryStatus.ShouldBe(status);
						page.Items[i].NotificationTime.ShouldBe(new DateTimeOffset(Start.AddSeconds(index)));
					}
					return elapsed;
				}

				var first = await ReadAsync(0);
				await ReadAsync(10);
				var samples = new double[20];
				for (var i = 0; i < samples.Length; i += 4)
				{
					var batch = await Task.WhenAll(Enumerable.Range(i, 4).Select(n => ReadAsync(n % 10 * 10)));
					batch.CopyTo(samples, i);
				}
				Array.Sort(samples);
				output.WriteLine($"{status} first={first:F1}ms warmup=1 n=20 concurrency=4 p50={samples[9]:F1} p95={samples[18]:F1} p99={samples[19]:F1} ms");
			}
		}

		private async Task SeedAsync(Guid school, int rows, string prefix)
		{
			using var scope = Factory.Services.CreateScope();
			var services = scope.ServiceProvider;
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(school);
			using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			var db = await services.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
			var rule = Guid.NewGuid();
			foreach (var index in Enumerable.Range(0, rows))
			{
				var instant = Start.AddSeconds(index);
				var row = NotificationInfo.Queue(school, Guid.NewGuid(), rule, DateOnly.FromDateTime(Start),
					EmployeeAttendanceStatusType.Present, $"{prefix} {index}", instant);
				if (index % 100 == 0)
				{
					row.TryClaim(instant, true).ShouldBeTrue();
					row.RecordOutcome(1, instant, false, false);
				}
				db.Add(row);
			}
			await unit.CompleteAsync();
		}
	}
}
