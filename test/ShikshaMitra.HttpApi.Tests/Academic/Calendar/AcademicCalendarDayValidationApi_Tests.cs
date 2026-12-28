using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using Shouldly;
using System;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.TenantSettings.AcademicYears;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.Academic.Calendar;

[Collection(ApiTestCollection.Name)]
[TestModule(TestTraits.Modules.Academic)]
public class AcademicCalendarDayValidationApi_Tests : ShikshaMitraApiTestBase
{
	public AcademicCalendarDayValidationApi_Tests(ShikshaMitraApiTestFactory factory) : base(factory)
	{
	}

	[Theory]
	[InlineData(false, null, HttpStatusCode.Unauthorized)]
	[InlineData(true, ShikshaMitraSubmodulePermissions.Academics.AcademicCalendar_CalendarManagement.View, HttpStatusCode.Forbidden)]
	[InlineData(true, ShikshaMitraSubmodulePermissions.Academics.AcademicCalendar_EmergencyClosure.View, HttpStatusCode.OK)]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Closure_List_Requires_Its_Own_Permission(bool authenticated, string? permission, HttpStatusCode expected)
	{
		using var client = Factory.CreateClient();
		if (authenticated)
		{
			client.DefaultRequestHeaders.Add(TestAuthHandler.TestTenantIdHeader, TestAuthHandler.TestTenantId);
			client.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, permission);
		}
		else
		{
			client.DefaultRequestHeaders.Add("X-Skip-Auth", "true");
		}

		using var response = await client.GetAsync("/api/academic/calendar-emergency-closures");
		response.StatusCode.ShouldBe(expected, await response.Content.ReadAsStringAsync());
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Closure_Settings_Control_Activation_Approval_And_Auto_Scan()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		var settingId = Guid.Empty;
		var createdDayId = Guid.Empty;
		var previous = (Enabled: true, Approval: false, AutoScan: true);
		var created = false;
		DateTime date = default;
		await InSchoolAsync(async services =>
		{
			var repository = services.GetRequiredService<IRepository<AcademicCalendarSetting, Guid>>();
			var setting = await repository.FindAsync(row => row.AcademicMediumId == Factory.SeededMediumId);
			if (setting == null)
			{
				setting = new AcademicCalendarSetting(Guid.NewGuid(), tenantId, Factory.SeededMediumId);
				await repository.InsertAsync(setting, autoSave: true);
				created = true;
			}
			settingId = setting.Id;
			previous = (setting.EnableEmergencyClosure, setting.EmergencyClosureRequiresPrincipalApproval, setting.AutoScanImpactedActivities);
			var year = await services.GetRequiredService<IRepository<AcademicYear, Guid>>().GetAsync(Factory.SeededAcademicYearId);
			var occupied = (await services.GetRequiredService<IRepository<AcademicCalendarDay, Guid>>().GetListAsync())
				.Select(day => day.Date.Date).ToHashSet();
			date = Enumerable.Range(0, (year.EndDate.Date - year.StartDate.Date).Days + 1)
				.Select(offset => year.StartDate.Date.AddDays(offset))
				.First(day => day.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday) && !occupied.Contains(day));
			setting.EnableEmergencyClosure = false;
			await repository.UpdateAsync(setting, autoSave: true);
		});

		try
		{
			using var client = Factory.CreateClient();
			client.DefaultRequestHeaders.Add(TestAuthHandler.TestTenantIdHeader, TestAuthHandler.TestTenantId);
			const string add = ShikshaMitraSubmodulePermissions.Academics.AcademicCalendar_EmergencyClosure.Add;
			client.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, add);
			var input = new CreateEmergencyClosureDto
			{
				AcademicMediumId = Factory.SeededMediumId, Date = date, Title = "Policy closure",
				AppliesToAll = true, AutoScanImpacts = true, NotifyTeachers = false, NotifyParents = false, NotifyStudents = false
			};
			const string route = "/api/academic/calendar-days/emergency-closure";
			using var disabled = await client.PostAsJsonAsync(route, input, JsonOptions);
			disabled.StatusCode.ShouldBe(HttpStatusCode.Forbidden, await disabled.Content.ReadAsStringAsync());
			await InSchoolAsync(async services =>
			{
				var repository = services.GetRequiredService<IRepository<AcademicCalendarSetting, Guid>>();
				var setting = await repository.GetAsync(settingId);
				setting.EnableEmergencyClosure = true;
				setting.EmergencyClosureRequiresPrincipalApproval = true;
				setting.AutoScanImpactedActivities = false;
				await repository.UpdateAsync(setting, autoSave: true);
			});
			using var denied = await client.PostAsJsonAsync(route, input, JsonOptions);
			denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
			client.DefaultRequestHeaders.Remove(AlwaysGrantPermissionChecker.TestPermissionsHeader);
			client.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
				$"{add},{ShikshaMitraSubmodulePermissions.Academics.AcademicCalendar_EmergencyClosure.Approve}");
			using var approved = await client.PostAsJsonAsync(route, input, JsonOptions);
			approved.StatusCode.ShouldBe(HttpStatusCode.OK, await approved.Content.ReadAsStringAsync());
			var days = await approved.Content.ReadFromJsonAsync<AcademicCalendarDayDto[]>(JsonOptions);
			days.ShouldNotBeNull();
			createdDayId = days.Single().Id;
			days.Single().AutoScanImpacts.ShouldBeFalse();
		}
		finally
		{
			await InSchoolAsync(async services =>
			{
				var repository = services.GetRequiredService<IRepository<AcademicCalendarSetting, Guid>>();
				var setting = await repository.GetAsync(settingId);
				if (createdDayId != Guid.Empty)
					await services.GetRequiredService<IRepository<AcademicCalendarDay, Guid>>().DeleteAsync(createdDayId, autoSave: true);
				if (created) await repository.DeleteAsync(setting, autoSave: true);
				else
				{
					setting.EnableEmergencyClosure = previous.Enabled;
					setting.EmergencyClosureRequiresPrincipalApproval = previous.Approval;
					setting.AutoScanImpactedActivities = previous.AutoScan;
					await repository.UpdateAsync(setting, autoSave: true);
				}
			});
		}
	}

	private async Task InSchoolAsync(Func<IServiceProvider, Task> action)
	{
		using var scope = Factory.Services.CreateScope();
		using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
		using var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		await action(scope.ServiceProvider);
		await uow.CompleteAsync();
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Update_Should_Return_Field_Validation_Errors_For_Oversized_Text()
	{
		using var client = Factory.CreateClient();
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestTenantIdHeader, TestAuthHandler.TestTenantId);
		client.DefaultRequestHeaders.Add(
			AlwaysGrantPermissionChecker.TestPermissionsHeader,
			ShikshaMitraSubmodulePermissions.Academics.AcademicCalendar_CalendarManagement.Edit);
		var input = new CreateCalendarDayDto
		{
			Date = new DateTimeOffset(2026, 9, 21, 0, 0, 0, TimeSpan.Zero),
			DayType = DayType.Holiday,
			Title = new string('T', AcademicCalendarConsts.CalendarDayTitleMaxLength + 1),
			Description = new string('D', AcademicCalendarConsts.CalendarDayDescriptionMaxLength + 1),
			AppliesToAll = true
		};

		var response = await client.PutAsJsonAsync(
			$"/api/academic/calendar-days/{Guid.NewGuid():D}",
			input,
			JsonOptions);

		response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync());
		using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
		var root = document.RootElement;
		root.GetProperty("errorCode").GetString().ShouldBe("VALIDATION_ERROR");
		var errors = root.GetProperty("errors");
		GetFieldError(errors, nameof(CreateCalendarDayDto.Title))
			.ShouldContain($"Title cannot exceed {AcademicCalendarConsts.CalendarDayTitleMaxLength} characters.");
		GetFieldError(errors, nameof(CreateCalendarDayDto.Description))
			.ShouldContain(
				$"Description cannot exceed {AcademicCalendarConsts.CalendarDayDescriptionMaxLength} characters.");
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Update_Should_Reject_A_Whitespace_Only_Title()
	{
		using var client = Factory.CreateClient();
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestTenantIdHeader, TestAuthHandler.TestTenantId);
		client.DefaultRequestHeaders.Add(
			AlwaysGrantPermissionChecker.TestPermissionsHeader,
			ShikshaMitraSubmodulePermissions.Academics.AcademicCalendar_CalendarManagement.Edit);
		var input = new CreateCalendarDayDto
		{
			Date = new DateTimeOffset(2026, 9, 21, 0, 0, 0, TimeSpan.Zero),
			DayType = DayType.Holiday,
			Title = "   ",
			Description = "A readable description",
			AppliesToAll = true
		};

		var response = await client.PutAsJsonAsync(
			$"/api/academic/calendar-days/{Guid.NewGuid():D}",
			input,
			JsonOptions);

		response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync());
		using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
		var root = document.RootElement;
		root.GetProperty("errorCode").GetString().ShouldBe("VALIDATION_ERROR");
		GetFieldError(root.GetProperty("errors"), nameof(CreateCalendarDayDto.Title))
			.ShouldBe("Title is required.");
	}

	private static string GetFieldError(JsonElement errors, string fieldName)
	{
		var property = errors.EnumerateObject().Single(x =>
			string.Equals(x.Name, fieldName, StringComparison.OrdinalIgnoreCase));
		return property.Value.EnumerateArray().First().GetString() ?? string.Empty;
	}
}
