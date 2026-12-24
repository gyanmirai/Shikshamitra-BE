using System;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.AttendanceImports;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Xunit;
using Biometric = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR.AttendanceAndLeave_BiometricAttendance;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

[Collection(ApiTestCollection.Name)]
[TestModule(TestTraits.Modules.HR)]
public partial class AttendanceDeviceEventApi_Tests(ShikshaMitraApiTestFactory factory) : AttendanceApiTestBase(factory)
{
	internal const string Route = "/api/hr/attendance/device-events";
	internal static readonly DateOnly Date = SeededAttendanceCalendar.WorkingDay;

	[Fact, TestTier(TestTraits.Tiers.Critical)]
	public async Task Unordered_punches_post_once_despite_unrelated_malformed_rows()
	{
		var employee = await CreateStaffAsync();
		var provider = Guid.NewGuid().ToString("N");
		var arrival = Punch(employee, "in", "08:00");
		var departure = Punch(employee, "out", "17:00");
		var first = await SendAsync(provider, departure, Punch(employee, "in", "invalid", "bad"));
		first[0].GetProperty("status").GetString().ShouldBe("pending");
		first[1].GetProperty("status").GetString().ShouldBe("rejected");
		var posted = await SendAsync(provider, arrival);
		posted.Single().GetProperty("status").GetString().ShouldBe("applied");
		var replay = await SendAsync(provider, departure, arrival);
		replay.ShouldAllBe(x => x.GetProperty("status").GetString() == "applied");
		replay[0].GetProperty("batchId").GetGuid().ShouldBe(replay[1].GetProperty("batchId").GetGuid());
		var conflict = await SendAsync(provider, Punch(employee, "in", "09:00"));
		conflict.Single().GetProperty("errorCode").GetString().ShouldBe(HRErrorCodes.AttendanceIntegrationConflict);
		var extra = await SendAsync(provider, Punch(employee, "out", "18:00", "extra"));
		extra.Single().GetProperty("errorCode").GetString().ShouldBe(HRErrorCodes.AttendanceDeviceExistingMark);
		extra.Single().GetProperty("canRetry").GetBoolean().ShouldBeFalse();
		var saved = await GetAttendanceAsync(employee, Date);
		saved.TimeIn!.Value.ToOffset(TimeSpan.FromHours(5.5)).Hour.ShouldBe(8);
		saved.TimeOut!.Value.ToOffset(TimeSpan.FromHours(5.5)).Hour.ShouldBe(17);
	}

	[Fact, TestTier(TestTraits.Tiers.Critical)]
	public async Task Interrupted_pair_is_recoverable_but_singletons_wait_for_their_peer()
	{
		var employee = await CreateStaffAsync();
		var provider = Guid.NewGuid().ToString("N");
		var first = (await SendAsync(provider, Punch(employee, "in", "08:00"))).Single();
		first.GetProperty("canRetry").GetBoolean().ShouldBeFalse();
		using var scope = Factory.Services.CreateScope();
		var tenant = Guid.Parse(TestAuthHandler.TestTenantId);
		using var current = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
		var storage = scope.ServiceProvider.GetRequiredService<IRepository<AttendanceDeviceEvent, Guid>>();
		var zone = (await scope.ServiceProvider.GetRequiredService<HrAttendanceTimeZoneStore>().ReadAsync()).Zone!;
		var time = new DateTimeOffset(Date.ToDateTime(new TimeOnly(17, 0)), TimeSpan.FromHours(5.5));
		await storage.InsertAsync(new AttendanceDeviceEvent(Guid.NewGuid(), tenant, Guid.Parse(TestAuthHandler.TestUserId),
			provider, "out", employee, time, "out", zone), true);
		var list = await Client.GetFromJsonAsync<JsonElement>($"{Route}?status=pending");
		var pending = list.GetProperty("items").EnumerateArray().Where(x => x.GetProperty("integrationProvider").GetString() == provider).ToList();
		pending.Count.ShouldBe(2);
		pending.ShouldAllBe(x => x.GetProperty("canRetry").GetBoolean());
		(await RetryAsync(first)).GetProperty("status").GetString().ShouldBe("applied");
	}

	[Fact, TestTier(TestTraits.Tiers.Critical)]
	public async Task Existing_confirmed_day_is_preserved_and_conflicting_or_undated_events_are_not_stored()
	{
		var employee = await CreateStaffAsync();
		var provider = Guid.NewGuid().ToString("N");
		using var mark = await Client.PostAsJsonAsync("/api/hr/attendance/integration-runs",
			new AttendanceIntegrationRunRequestDto
			{
				FileName = "existing.json", ExternalCorrelationId = Guid.NewGuid().ToString("N"),
				IntegrationProvider = provider,
				Rows = [new()
				{
					EmployeeId = employee, AttendanceDate = Date.ToString("yyyy-MM-dd"),
					Status = EmployeeAttendanceStatusType.Present,
					TimeIn = $"{Date:yyyy-MM-dd}T09:00:00+05:30", TimeOut = $"{Date:yyyy-MM-dd}T18:00:00+05:30"
				}]
			}, JsonOptions);
		mark.StatusCode.ShouldBe(HttpStatusCode.OK, await mark.Content.ReadAsStringAsync());
		var before = await GetAttendanceAsync(employee, Date);
		var invalid = await SendAsync(provider, Punch(employee, "in", "08:00"), Punch(employee, "in", "08:30"),
			new { employeeId = employee, direction = "out", externalEventId = "out", occurredAt = $"{Date:yyyy-MM-dd}" });
		invalid.ShouldAllBe(x => x.GetProperty("status").GetString() == "rejected");
		var result = await SendAsync(provider, Punch(employee, "in", "08:00"), Punch(employee, "out", "17:00"));
		result.ShouldAllBe(x => x.GetProperty("errorCode").GetString() == HRErrorCodes.AttendanceDeviceExistingMark);
		var after = await GetAttendanceAsync(employee, Date);
		after.Id.ShouldBe(before.Id);
		after.TimeIn.ShouldBe(before.TimeIn);
		after.TimeOut.ShouldBe(before.TimeOut);
	}

	[Fact, TestTier(TestTraits.Tiers.Critical)]
	public async Task Locked_day_records_both_exceptions_and_explicit_retry_posts_once_after_unlock()
	{
		var employee = await CreateStaffAsync();
		var provider = Guid.NewGuid().ToString("N");
		using var scope = Factory.Services.CreateScope();
		var tenant = Guid.Parse(TestAuthHandler.TestTenantId);
		using var current = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
		var locks = scope.ServiceProvider.GetRequiredService<IRepository<StaffAttendanceDayLock, Guid>>();
		var day = new StaffAttendanceDayLock(Guid.NewGuid(), tenant, Date, Guid.NewGuid(), DateTime.UtcNow);
		await locks.InsertAsync(day, true);
		JsonElement[] result;
		try
		{
			result = await SendAsync(provider, Punch(employee, "in", "08:00"), Punch(employee, "out", "17:00"));
			result.ShouldAllBe(x => x.GetProperty("errorCode").GetString() == HRErrorCodes.TakeAttendanceDayLocked);
			result.ShouldAllBe(x => x.GetProperty("canRetry").GetBoolean());
		}
		finally { await locks.DeleteAsync(day, true); }

		var replay = await SendAsync(provider, Punch(employee, "out", "17:00"));
		replay.Single().GetProperty("status").GetString().ShouldBe("failed");
		var list = await Client.GetFromJsonAsync<JsonElement>($"{Route}?status=failed&maxResultCount=2");
		list.GetProperty("items").GetArrayLength().ShouldBe(2);
		var retry = await RetryAsync(result[0]);
		retry.GetProperty("status").GetString().ShouldBe("applied");
		var repeated = await RetryAsync(result[1]);
		repeated.GetProperty("batchId").GetGuid().ShouldBe(retry.GetProperty("batchId").GetGuid());
	}

	[Fact, TestTier(TestTraits.Tiers.Critical)]
	public async Task Cannot_guess_a_pair_or_bypass_capture_mode()
	{
		var employee = await CreateStaffAsync();
		var provider = Guid.NewGuid().ToString("N");
		var duplicate = await CreateStaffAsync();
		var sameSide = await SendAsync(provider, Punch(duplicate, "in", "07:00", "s1"), Punch(duplicate, "in", "08:00", "s2"));
		sameSide.ShouldAllBe(x => x.GetProperty("errorCode").GetString() == HRErrorCodes.AttendanceDeviceAmbiguousPair);
		foreach (var row in sameSide)
			if (row.TryGetProperty("pairedOccurredAt", out var other)) other.ValueKind.ShouldBe(JsonValueKind.Null);
		var result = await SendAsync(provider, Punch(employee, "in", "08:00"),
			Punch(employee, "out", "17:00"), Punch(employee, "in", "09:00", "third"));
		result.ShouldAllBe(x => x.GetProperty("errorCode").GetString() == HRErrorCodes.AttendanceDeviceAmbiguousPair);
		result.ShouldAllBe(x => !x.GetProperty("canRetry").GetBoolean());
		(await RetryAsync(result[0])).GetProperty("status").GetString().ShouldBe("failed");
		var manual = await CreateStaffAsync(AttendanceCaptureMode.ManualStatus);
		result = await SendAsync(provider, Punch(manual, "in", "08:00", "m1"), Punch(manual, "out", "17:00", "m2"));
		result.ShouldAllBe(x => x.GetProperty("errorCode").GetString() == HRErrorCodes.AttendanceDevicePolicyRequired);
	}

	[Fact, TestTier(TestTraits.Tiers.Critical)]
	public async Task Viewing_and_recording_are_independent_and_retry_requires_both()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		using var reader = Factory.CreateClient();
		reader.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, Biometric.View);
		using var writer = Factory.CreateClient();
		writer.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, Biometric.Add);
		(await reader.GetAsync(Route)).StatusCode.ShouldBe(HttpStatusCode.OK);
		(await writer.GetAsync(Route)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		(await reader.PostAsJsonAsync(Route, new { integrationProvider = "test", events = new[] { new { } } }))
			.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		var retry = $"{Route}/{Guid.NewGuid()}/retry";
		(await reader.PostAsync(retry, null)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		(await writer.PostAsync(retry, null)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
	}

	private async Task<JsonElement> RetryAsync(JsonElement item)
	{
		using var retry = await Client.PostAsync($"{Route}/{item.GetProperty("id").GetGuid()}/retry", null);
		retry.StatusCode.ShouldBe(HttpStatusCode.OK, await retry.Content.ReadAsStringAsync());
		return await retry.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
	}

	internal async Task<Guid> CreateStaffAsync(AttendanceCaptureMode mode = AttendanceCaptureMode.Integrated)
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, "DeviceEvents",
			dateOfJoining: Date.AddDays(-1).ToDateTime(TimeOnly.MinValue));
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, employee.Id);
		await EmployeeTestHelper.SetWorkShiftForTestAsync(Factory, employee.Id, Factory.SeededShiftId, Date);
		await AssignCapturePolicyAsync(employee.Id, Date, mode);
		return employee.Id;
	}

	internal static object Punch(Guid employeeId, string direction, string time, string? id = null) => new
	{
		employeeId, direction, externalEventId = id ?? direction, occurredAt = $"{Date:yyyy-MM-dd}T{time}:00+05:30"
	};

	private async Task<JsonElement[]> SendAsync(string integrationProvider, params object[] events)
	{
		using var response = await Client.PostAsJsonAsync(Route, new { integrationProvider, events }, JsonOptions);
		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
		return (await response.Content.ReadFromJsonAsync<JsonElement[]>(JsonOptions))!;
	}
}
