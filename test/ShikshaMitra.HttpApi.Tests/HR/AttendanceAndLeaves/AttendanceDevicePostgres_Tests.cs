using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Autofac;
using Autofac.Core.Lifetime;
using Autofac.Core.Resolving;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.HR.AttendanceAndLeaves.NotificationHistories;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.AttendanceAndLeaves.TakeAttendance;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll;
using ShikshaMitra.HR.Payroll.AttendanceImports;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.Students.Portal;
using Shouldly;
using Volo.Abp.Application.Dtos;
using Xunit;
using static ShikshaMitra.HR.AttendanceAndLeaves.AttendanceDeviceEventApi_Tests;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

[Collection(ApiTestCollection.Name)]
public class AttendanceDevicePostgres_Tests
{
	[PayrollPostgresFact]
	public async Task Split_punches_and_racing_replays_across_hosts_create_one_mark_and_one_delivery()
	{
		using var first = new PayrollPostgresTestFactory();
		var setup = new AttendanceDeviceEventApi_Tests(first);
		var employee = await setup.CreateStaffAsync();
		using var a = first.CreateClient();
		using var second = new AttachedFactory();
		using var b = second.CreateClient();
		var scenario = new Scenario(first);
		await scenario.RunAsync(employee, a, b);
		await scenario.VerifyBatchRecoveryAsync(first.Barrier, a, b, await setup.CreateStaffAsync(), await setup.CreateStaffAsync());
		// The seeded full-day shift starts at 07:00. Only the late case needs the history check.
		await scenario.VerifyPostingActivationsAsync(a, await setup.CreateStaffAsync(), "07:00", expectedHolidayReaders: 1);
		await scenario.VerifyPostingActivationsAsync(a, await setup.CreateStaffAsync(), "08:00", expectedHolidayReaders: 2);
	}

	private sealed class Scenario(ShikshaMitraApiTestFactory factory) : AttendanceApiTestBase(factory)
	{
		private static async Task<JsonElement> PostAsync(HttpClient host, object item)
		{
			var payload = new { integrationProvider = "test-device", events = new[] { item } };
			using var response = await host.PostAsJsonAsync(Route, payload, JsonOptions);
			response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
			return (await response.Content.ReadFromJsonAsync<JsonElement[]>(JsonOptions))!.Single();
		}

		internal async Task VerifyPostingActivationsAsync(HttpClient host, Guid employee, string start, int expectedHolidayReaders)
		{
			// Observe only this host's request scopes. Keep the real ABP registrations and proxies.
			var root = Factory.Services.GetRequiredService<ILifetimeScope>();
			int entries = 0, reconcilers = 0, pairs = 0, portalActivations = 0;
			int registerReaders = 0, windowResolvers = 0, holidayReaders = 0;
			void Count(object? sender, ResolveRequestCompletingEventArgs args)
			{
				if (!args.RequestContext.NewInstanceActivated) return;
				switch (args.RequestContext.Instance)
				{
					case TakeAttendanceEntryWriter: Interlocked.Increment(ref entries); break;
					case AttendanceLatePenaltyReconciler: Interlocked.Increment(ref reconcilers); break;
					case AttendanceDevicePairWriter: Interlocked.Increment(ref pairs); break;
					case AttendanceRegisterLookupReader: Interlocked.Increment(ref registerReaders); break;
					case AttendanceAvailabilityWindowResolver: Interlocked.Increment(ref windowResolvers); break;
					case StaffHolidayReader: Interlocked.Increment(ref holidayReaders); break;
					case StudentAppAccessEnforcement: Interlocked.Increment(ref portalActivations); break;
				}
			}
			void Observe(object? sender, LifetimeScopeBeginningEventArgs args)
			{
				args.LifetimeScope.ChildLifetimeScopeBeginning += Observe;
				args.LifetimeScope.ResolveOperationBeginning += (_, operation) =>
					operation.ResolveOperation.ResolveRequestBeginning += (_, request) =>
						request.RequestContext.RequestCompleting += Count;
			}

			root.ChildLifetimeScopeBeginning += Observe;
			try
			{
				var arrival = Punch(employee, "in", start, $"activation-in-{employee:N}");
				var departure = Punch(employee, "out", "17:00", $"activation-out-{employee:N}");
				(await PostAsync(host, arrival)).GetProperty("status").GetString().ShouldBe("pending");
				(entries, reconcilers, pairs).ShouldBe((0, 0, 0));
				holidayReaders.ShouldBe(0);

				var posted = await PostAsync(host, departure);
				posted.GetProperty("status").GetString().ShouldBe("applied");
				(entries, reconcilers, pairs).ShouldBe((1, 0, 1));
				holidayReaders.ShouldBe(expectedHolidayReaders);

				var replay = await PostAsync(host, departure);
				replay.GetProperty("id").GetGuid().ShouldBe(posted.GetProperty("id").GetGuid());
				replay.GetProperty("batchId").GetGuid().ShouldBe(posted.GetProperty("batchId").GetGuid());
				(entries, reconcilers, pairs).ShouldBe((1, 0, 1));
				(registerReaders, windowResolvers, holidayReaders).ShouldBe((0, 0, expectedHolidayReaders));
				portalActivations.ShouldBe(0);

				// Verify the observer can detect the deferred services.
				using var scope = Factory.Services.CreateScope();
				scope.ServiceProvider.GetRequiredService<AttendanceLatePenaltyReconciler>();
				scope.ServiceProvider.GetRequiredService<StudentAppAccessEnforcement>();
				scope.ServiceProvider.GetRequiredService<AttendanceRegisterLookupReader>();
				scope.ServiceProvider.GetRequiredService<AttendanceAvailabilityWindowResolver>();
				reconcilers.ShouldBe(1);
				portalActivations.ShouldBe(1);
				registerReaders.ShouldBeGreaterThan(0);
				windowResolvers.ShouldBeGreaterThan(0);
			}
			finally
			{
				root.ChildLifetimeScopeBeginning -= Observe;
			}
		}

		internal async Task RunAsync(Guid employee, HttpClient a, HttpClient b)
		{
			using var enabled = await a.PostAsJsonAsync("/api/attendance/automated-notifications",
				new AutomatedNotificationsSettingsDto
				{
					EmployeeAttendanceStatusType = EmployeeAttendanceStatusType.Present,
					NotificationMethods = [NotificationMethodType.Email]
				}, JsonOptions);
			enabled.StatusCode.ShouldBe(HttpStatusCode.Created, await enabled.Content.ReadAsStringAsync());

			var start = Punch(employee, "in", "08:00");
			var end = Punch(employee, "out", "17:00");
			var first = await PostAsync(a, end);
			first.GetProperty("status").GetString().ShouldBe("pending");
			var replies = await Task.WhenAll(PostAsync(a, start), PostAsync(b, start));
			replies.ShouldAllBe(x => x.GetProperty("status").GetString() == "applied");
			replies.Select(x => x.GetProperty("id").GetGuid()).Distinct().Count().ShouldBe(1);
			var replay = await PostAsync(b, end);
			replay.GetProperty("id").GetGuid().ShouldBe(first.GetProperty("id").GetGuid());
			replies.ShouldAllBe(x => x.GetProperty("batchId").GetGuid() == replay.GetProperty("batchId").GetGuid());
			var mark = await GetAttendanceAsync(employee, Date);
			mark.StatusType.ShouldBe(EmployeeAttendanceStatusType.Present);
			var history = await b.GetFromJsonAsync<PagedResultDto<NotificationInfoDto>>(
				"/api/attendance/notifications", JsonOptions);
			history!.TotalCount.ShouldBe(1);
			history.Items.Single().DeliveryStatus.ShouldBe("PENDING");
			history.Items.Single().AttendanceDate.ShouldBe(Date);
		}

		internal async Task VerifyBatchRecoveryAsync(PayrollCalculationBarrier barrier, HttpClient a, HttpClient b,
			Guid first, Guid second)
		{
			const string provider = "batch-recovery";
			var request = new
			{
				integrationProvider = provider,
				events = new[]
				{
					Punch(first, "in", "08:00", "a1"), Punch(first, "out", "17:00", "a2"),
					Punch(second, "in", "08:15", "b1"), Punch(second, "out", "17:15", "b2")
				}
			};
			barrier.FailNextCommand("INSERT INTO \"HR_AttendanceImportRows\"",
				new Npgsql.PostgresException("Connection limit reached", "ERROR", "ERROR", "53300"));
			using var failed = await a.PostAsJsonAsync(Route, request, JsonOptions);
			barrier.InjectedCommandFailed.ShouldBeTrue();
			failed.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable, await failed.Content.ReadAsStringAsync());
			failed.Headers.RetryAfter?.Delta.ShouldBe(TimeSpan.FromSeconds(1));
			var pending = await b.GetFromJsonAsync<PagedResultDto<AttendanceDeviceEventDto>>(
				$"{Route}?status=pending", JsonOptions);
			var original = pending!.Items.Where(x => x.IntegrationProvider == provider)
				.ToDictionary(x => x.ExternalEventId!, x => x.Id!.Value);
			original.Count.ShouldBe(4);

			using var retry = await b.PostAsJsonAsync(Route, request, JsonOptions);
			retry.StatusCode.ShouldBe(HttpStatusCode.OK, await retry.Content.ReadAsStringAsync());
			var rows = (await retry.Content.ReadFromJsonAsync<AttendanceDeviceEventDto[]>(JsonOptions))!;
			rows.Length.ShouldBe(4);
			rows.ShouldAllBe(x => x.Status == "applied" && x.Id == original[x.ExternalEventId!] && x.BatchId.HasValue);
			rows.Select(x => x.BatchId).Distinct().Count().ShouldBe(1);
			(await GetAttendanceAsync(first, Date)).StatusType.ShouldBe(EmployeeAttendanceStatusType.Present);
			(await GetAttendanceAsync(second, Date)).StatusType.ShouldBe(EmployeeAttendanceStatusType.Present);
			var history = await a.GetFromJsonAsync<PagedResultDto<NotificationInfoDto>>(
				"/api/attendance/notifications", JsonOptions);
			history!.TotalCount.ShouldBe(3);
		}
	}
}
