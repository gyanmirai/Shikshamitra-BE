using System;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.AttendanceImports;
using ShikshaMitra.HR.WorkShifts;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using ShikshaMitra.Settings;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.SettingManagement;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

[Collection(ApiTestCollection.Name)]
[TestModule(TestTraits.Modules.HR)]
public class AttendanceSchoolClockApi_Tests(ShikshaMitraApiTestFactory factory) : AttendanceApiTestBase(factory)
{
	[Theory]
	[InlineData("09:07", "17:00")]
	[InlineData("{0}T09:07:00", "{0}T17:00:00")]
	[InlineData("{0} 09:07:00", "{0} 17:00:00")]
	[InlineData("{0}T09:07:00+05:30", "{0}T17:00:00+05:30")]
	[InlineData("{0}T03:37:00Z", "{0}T11:30:00Z")]
	[InlineData("{1}T15:37:00-12:00", "{1}T23:30:00-12:00")]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Equivalent_instants_use_the_same_school_clock_for_lateness(string arrival, string departure)
	{
		await WithShiftAsync(async (id, date) =>
		{
			await SaveAsync(id, date, arrival, departure);
			var row = await GetAttendanceAsync(id, date);
			row.SchoolLocalTimeIn.ShouldBe(new TimeOnly(9, 7));
			row.ResolvedPunchInUtc.ShouldBe(new DateTimeOffset(date.ToDateTime(new TimeOnly(3, 37)), TimeSpan.Zero));
			row.StatusType.ShouldBe(EmployeeAttendanceStatusType.FullDayLeave);
		});
	}

	[Theory]
	[InlineData("{1}T09:07:00")]
	[InlineData("{1} 09:07:00")]
	[InlineData("{0}T23:00:00Z")]
	[InlineData("{1}T09:07:00+05:30")]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Punch_outside_school_date_is_rejected_without_saving(string arrival)
	{
		await WithShiftAsync(async (id, date) =>
		{
			await SaveAsync(id, date, arrival, "17:00", HttpStatusCode.BadRequest);
			await SaveAsync(id, date, "09:05", "17:00");
			(await GetAttendanceAsync(id, date)).StatusType.ShouldBe(EmployeeAttendanceStatusType.Present);
		});
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Second_late_arrival_counts_prior_school_clock_and_excludes_exact_grace()
	{
		await WithShiftAsync(async (id, date) =>
		{
			await SaveAsync(id, date, "{0}T03:35:00Z", "{0}T11:30:00Z");
			await SaveAsync(id, date.AddDays(1), "{0}T03:37:00Z", "{0}T11:30:00Z");
			await SaveAsync(id, date.AddDays(2), "09:07", "17:00");
			(await GetAttendanceAsync(id, date)).StatusType.ShouldBe(EmployeeAttendanceStatusType.Present);
			(await GetAttendanceAsync(id, date.AddDays(1))).StatusType.ShouldBe(EmployeeAttendanceStatusType.Present);
			(await GetAttendanceAsync(id, date.AddDays(2))).StatusType.ShouldBe(EmployeeAttendanceStatusType.FullDayLeave);
		}, penaltyThreshold: 2);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Correcting_earlier_lateness_recalculates_subsequent_penalties_in_both_directions()
	{
		await WithShiftAsync(async (id, date) =>
		{
			var later = date.AddDays(1);
			await SaveAsync(id, date, "09:07", "17:00");
			await SaveAsync(id, later, "09:07", "17:00");
			(await GetAttendanceAsync(id, later)).StatusType.ShouldBe(EmployeeAttendanceStatusType.FullDayLeave);

			await CorrectAsync(id, date, "09:05");
			var restored = await GetAttendanceAsync(id, later);
			restored.StatusType.ShouldBe(EmployeeAttendanceStatusType.Present);
			restored.SchoolLocalTimeIn.ShouldBe(new TimeOnly(9, 7));

			await CorrectAsync(id, date, "09:06");
			(await GetAttendanceAsync(id, later)).StatusType.ShouldBe(EmployeeAttendanceStatusType.FullDayLeave);
		}, penaltyThreshold: 2);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Backdated_punch_respects_a_later_day_lock_and_preserves_worked_time_after_reversal()
	{
		await WithShiftAsync(async (id, date) =>
		{
			var later = date.AddDays(1);
			await SaveAsync(id, later, "09:07", "13:00");
			(await GetAttendanceAsync(id, later)).StatusType.ShouldBe(EmployeeAttendanceStatusType.HalfDayLeave);
			await SaveAsync(id, date, "09:07", "17:00");
			(await GetAttendanceAsync(id, later)).StatusType.ShouldBe(EmployeeAttendanceStatusType.FullDayLeave);
			var url = $"/api/hr/attendance/take-attendance/day/lock?attendanceDate={later:yyyy-MM-dd}";
			using var locked = await Client.PostAsync(url, null);
			locked.EnsureSuccessStatusCode();
			try
			{
				await CorrectAsync(id, date, "09:00", HttpStatusCode.BadRequest);
				(await GetAttendanceAsync(id, date)).SchoolLocalTimeIn.ShouldBe(new TimeOnly(9, 7));
				(await GetAttendanceAsync(id, later)).StatusType.ShouldBe(EmployeeAttendanceStatusType.FullDayLeave);
			}
			finally
			{
				using var unlocked = await Client.DeleteAsync(url);
				unlocked.EnsureSuccessStatusCode();
			}
			await CorrectAsync(id, date, "09:00");
			(await GetAttendanceAsync(id, later)).StatusType.ShouldBe(EmployeeAttendanceStatusType.HalfDayLeave);
		}, penaltyThreshold: 2);
	}

	[Fact, TestTier(TestTraits.Tiers.Critical)]
	public async Task Backdated_integration_and_register_edits_update_later_attendance_without_replacing_punches()
	{
		await WithShiftAsync(async (id, date) =>
		{
			var later = date.AddDays(1);
			await SaveAsync(id, later, "09:07", "17:00");
			using var run = await Client.PostAsJsonAsync("/api/hr/attendance/integration-runs", new AttendanceIntegrationRunRequestDto
			{
				ExternalCorrelationId = Guid.NewGuid().ToString("N"),
				FileName = $"backdated-{Guid.NewGuid():N}.json",
				Rows = [new AttendanceIntegrationRunRowDto
				{
					EmployeeId = id, AttendanceDate = $"{date:yyyy-MM-dd}",
					TimeIn = $"{date:yyyy-MM-dd}T09:07:00+05:30", TimeOut = $"{date:yyyy-MM-dd}T17:00:00+05:30",
					Status = EmployeeAttendanceStatusType.Present
				}]
			}, JsonOptions);
			run.StatusCode.ShouldBe(HttpStatusCode.OK, await run.Content.ReadAsStringAsync());
			(await GetAttendanceAsync(id, later)).StatusType.ShouldBe(EmployeeAttendanceStatusType.FullDayLeave);
			using var edit = await Client.PostAsJsonAsync("/api/hr/attendance/register/adjust", new
			{
				employeeId = id, attendanceDate = $"{date:yyyy-MM-dd}", statusWire = "PRESENT",
				inPunchEdit = new { operation = "replace", value = "09:00" }, outPunchEdit = new { operation = "keep" }
			}, JsonOptions);
			edit.StatusCode.ShouldBe(HttpStatusCode.OK, await edit.Content.ReadAsStringAsync());
			var restored = await GetAttendanceAsync(id, later);
			restored.StatusType.ShouldBe(EmployeeAttendanceStatusType.Present);
			restored.SchoolLocalTimeIn.ShouldBe(new TimeOnly(9, 7));
			restored.Source.ShouldBe(AttendanceRecordSource.ManualTime);
		}, penaltyThreshold: 2);
	}

	private async Task CorrectAsync(Guid employeeId, DateOnly date, string arrival, HttpStatusCode expected = HttpStatusCode.OK)
	{
		using var result = await Client.PostAsJsonAsync("/api/hr/attendance/take-attendance/day/save", new
		{
			attendanceDate = date.ToString("yyyy-MM-dd"),
			entries = new[] { new { employeeId, statusWire = "PRESENT",
				inPunchEdit = new { operation = "replace", value = arrival }, outPunchEdit = new { operation = "keep" } } }
		});
		result.StatusCode.ShouldBe(expected, await result.Content.ReadAsStringAsync());
	}

	private async Task SaveAsync(Guid employeeId, DateOnly date, string arrival, string departure,
		HttpStatusCode expected = HttpStatusCode.OK)
	{
		string Format(string value) => string.Format(value, date.ToString("yyyy-MM-dd"), date.AddDays(-1).ToString("yyyy-MM-dd"));
		using var response = await Client.PostAsJsonAsync("/api/hr/attendance/take-attendance/day/save", new
		{
			attendanceDate = date.ToString("yyyy-MM-dd"),
			entries = new[] { new { employeeId, statusWire = "PRESENT", inTime = Format(arrival), outTime = Format(departure) } }
		});
		response.StatusCode.ShouldBe(expected, await response.Content.ReadAsStringAsync());
	}

	[Fact, TestTier(TestTraits.Tiers.Critical)]
	public async Task Delayed_device_checkout_recalculates_a_later_penalty_once_across_replays()
	{
		await WithShiftAsync(async (employeeId, date) =>
		{
			var provider = Guid.NewGuid().ToString("N");
			async Task<AttendanceDeviceEventDto> SendAsync(DateOnly day, string direction, string time)
			{
				var punch = new
				{
					employeeId, direction, externalEventId = $"{day:yyyyMMdd}-{direction}",
					occurredAt = $"{day:yyyy-MM-dd}T{time}:00+05:30"
				};
				using var response = await Client.PostAsJsonAsync(AttendanceDeviceEventApi_Tests.Route,
					new { integrationProvider = provider, events = new[] { punch } }, JsonOptions);
				response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
				return (await response.Content.ReadFromJsonAsync<AttendanceDeviceEventDto[]>(JsonOptions))!.Single();
			}

			var later = date.AddDays(1);
			(await SendAsync(date, "in", "09:07")).Status.ShouldBe("pending");
			(await SendAsync(later, "in", "09:07")).Status.ShouldBe("pending");
			(await SendAsync(later, "out", "17:00")).Status.ShouldBe("applied");
			var original = await GetAttendanceAsync(employeeId, later);
			original.StatusType.ShouldBe(EmployeeAttendanceStatusType.Present);

			var checkout = await SendAsync(date, "out", "17:00");
			checkout.Status.ShouldBe("applied");
			(await SendAsync(date, "out", "17:00")).BatchId.ShouldBe(checkout.BatchId);
			var adjusted = await GetAttendanceAsync(employeeId, later);
			adjusted.Id.ShouldBe(original.Id);
			adjusted.StatusType.ShouldBe(EmployeeAttendanceStatusType.FullDayLeave);
			adjusted.TimeIn.ShouldBe(original.TimeIn);
			adjusted.TimeOut.ShouldBe(original.TimeOut);
		}, penaltyThreshold: 2, mode: AttendanceCaptureMode.Integrated);
	}

	private async Task WithShiftAsync(Func<Guid, DateOnly, Task> assertions, int penaltyThreshold = 1,
		AttendanceCaptureMode mode = AttendanceCaptureMode.ManualWithTime)
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var date = SeededAttendanceCalendar.WorkingDay;
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, $"Clock{Guid.NewGuid():N}",
			dateOfJoining: date.AddDays(-10).ToDateTime(TimeOnly.MinValue));
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, employee.Id);
		await AssignCapturePolicyAsync(employee.Id, date, mode,
			penalizeLateArrival: true, penaltyThreshold: penaltyThreshold);
		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
		var units = services.GetRequiredService<IUnitOfWorkManager>();
		var settings = services.GetRequiredService<ISettingManager>();
		const string key = ShikshaMitraSettingDefinitionProvider.HrReportingTimeZone;
		using (var unit = units.Begin(requiresNew: true))
		{
			var shift = new EmployeeWorkShift(Guid.NewGuid(), tenantId, $"Clock {Guid.NewGuid():N}", new(9, 0), new(17, 0));
			await services.GetRequiredService<IRepository<EmployeeWorkShift, Guid>>().InsertAsync(shift);
			await services.GetRequiredService<IRepository<EmployeeShiftAssignment, Guid>>()
				.InsertAsync(new EmployeeShiftAssignment(Guid.NewGuid(), employee.Id, shift, date));
			await settings.SetForTenantAsync(tenantId, key, "Asia/Kolkata", forceToSet: true);
			await unit.CompleteAsync();
		}
		try
		{
			await assertions(employee.Id, date);
		}
		finally
		{
			using var unit = units.Begin(requiresNew: true);
			await settings.SetForTenantAsync(tenantId, key, ShikshaMitraSettingDefinitionProvider.DefaultHrReportingTimeZone, forceToSet: true);
			await unit.CompleteAsync();
		}
	}
}
