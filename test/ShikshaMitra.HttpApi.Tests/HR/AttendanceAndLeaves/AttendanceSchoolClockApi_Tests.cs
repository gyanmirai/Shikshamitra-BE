using System;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.Employees;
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

	private async Task WithShiftAsync(Func<Guid, DateOnly, Task> assertions, int penaltyThreshold = 1)
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var date = SeededAttendanceCalendar.WorkingDay;
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, $"Clock{Guid.NewGuid():N}",
			dateOfJoining: date.AddDays(-10).ToDateTime(TimeOnly.MinValue));
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, employee.Id);
		await AssignCapturePolicyAsync(employee.Id, date, AttendanceCaptureMode.ManualWithTime,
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
