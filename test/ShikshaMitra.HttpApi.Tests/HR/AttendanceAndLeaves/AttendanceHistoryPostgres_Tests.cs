using System;
using System.Diagnostics;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.HR.AttendanceAndLeaves.NotificationHistories;
using ShikshaMitra.HR.Employees;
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
			using var peer = new AttachedFactory();
			using var other = peer.CreateClient();
			foreach (var client in new[] { Client, other })
				client.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
					ShikshaMitraSubmodulePermissions.HR.Notification.View);
			factory.Barrier.Observe("\"DueAt\"");
			foreach (var status in new[] { "PENDING", "FAILED" })
			{
				var order = status == "PENDING" ? "asc" : "desc";
				async Task<double> ReadAsync(HttpClient client, int skip, bool cold = false)
				{
					var start = Stopwatch.GetTimestamp();
					using var response = await client.GetAsync(
						$"/api/attendance/notifications?deliveryStatus={status}&sorting=NotificationTime%20{order}&skipCount={skip}&maxResultCount=10");
					var elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
					response.EnsureSuccessStatusCode();
					if (cold && response.Headers.TryGetValues("Server-Timing", out var timing))
						output.WriteLine($"{status} first={elapsed:F1}ms {string.Join(", ", timing)}");
					var page = await response.Content.ReadFromJsonAsync<PagedResultDto<NotificationInfoDto>>(JsonOptions);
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

				var first = await Task.WhenAll(ReadAsync(Client, 0, true), ReadAsync(other, 0, true));
				await Task.WhenAll(ReadAsync(Client, 10), ReadAsync(other, 10));
				var samples = new double[200];
				for (var i = 0; i < samples.Length; i += 4)
				{
					var batch = await Task.WhenAll(Enumerable.Range(i, 4).Select(n => ReadAsync(n % 2 == 0 ? Client : other, n % 10 * 10)));
					batch.CopyTo(samples, i);
				}
				Array.Sort(samples);
				output.WriteLine($"{status} first max={first.Max():F1}ms warmup=2 n=200 concurrency=4 p50={samples[99]:F1} p95={samples[189]:F1} p99={samples[197]:F1} ms");
			}
			factory.Barrier.Observed.IsCompleted.ShouldBeFalse("History lists must not fetch worker claim fields.");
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
