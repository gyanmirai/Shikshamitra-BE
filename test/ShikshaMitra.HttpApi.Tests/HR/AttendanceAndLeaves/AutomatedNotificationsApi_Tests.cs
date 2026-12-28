using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using Shouldly;
using Volo.Abp.Application.Dtos;
using Xunit;
using Permission = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR.Notification;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

[Collection(ApiTestCollection.Name)]
[TestModule(TestTraits.Modules.HR)]
public class AutomatedNotificationsApi_Tests : ShikshaMitraApiTestBase
{
	private const string BaseUrl = "/api/attendance/automated-notifications";

	public AutomatedNotificationsApi_Tests(ShikshaMitraApiTestFactory factory) : base(factory) { }

	[Fact]
	public async Task Omitted_status_must_not_enable_present_email()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		using var response = await Client.PostAsJsonAsync(BaseUrl, new { notificationMethods = new[] { 0 } }, JsonOptions);
		response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
	}

	[Fact]
	public async Task View_Alone_Cannot_Change_School_Settings()
	{
		var saved = await CreateSettingAsync();
		Client.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, Permission.View);
		using var list = await Client.GetAsync(BaseUrl);
		list.StatusCode.ShouldBe(HttpStatusCode.OK);
		using var create = await Client.PostAsJsonAsync(BaseUrl, new AutomatedNotificationsSettingsDto
		{
			NotificationMethods = [NotificationMethodType.Email]
		}, JsonOptions);
		using var update = await Client.PutAsJsonAsync($"{BaseUrl}/{saved.Id}", saved, JsonOptions);
		using var delete = await Client.DeleteAsync($"{BaseUrl}/{saved.Id}");
		create.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		update.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		delete.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
	}

	[Fact]
	public async Task School_Wide_Add_Without_View_Cannot_Read_Or_Create()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		Client.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, Permission.Add);
		using var list = await Client.GetAsync(BaseUrl);
		using var create = await Client.PostAsJsonAsync(BaseUrl, new AutomatedNotificationsSettingsDto
		{
			NotificationMethods = [NotificationMethodType.Email]
		}, JsonOptions);
		list.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		create.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
	}

	[Fact]
	public async Task Host_Cannot_Read_Or_Create_School_Settings()
	{
		Client.DefaultRequestHeaders.Add(TestAuthHandler.TestTenantIdHeader, "host");
		using var list = await Client.GetAsync(BaseUrl);
		using var create = await Client.PostAsJsonAsync(BaseUrl, new AutomatedNotificationsSettingsDto
		{
			NotificationMethods = [NotificationMethodType.Email]
		}, JsonOptions);
		list.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		create.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
	}

	#region Tier 0 — Critical

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Should_Create_Notification_Setting()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var input = new AutomatedNotificationsSettingsDto
		{
			EmployeeAttendanceStatusType = EmployeeAttendanceStatusType.FullDayLeave,
			NotificationMethods = new List<NotificationMethodType>
			{
				NotificationMethodType.Email,
			},
		};

		var response = await Client.PostAsJsonAsync(BaseUrl, input, JsonOptions);

		response.StatusCode.ShouldBe(HttpStatusCode.Created);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Should_Get_Notification_Setting_List()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var response = await Client.GetAsync($"{BaseUrl}?SkipCount=0&MaxResultCount=10");

		response.StatusCode.ShouldBe(HttpStatusCode.OK);
		var body = await response.Content.ReadFromJsonAsync<PagedResultDto<AutomatedNotificationsSettingsDto>>(JsonOptions);
		body.ShouldNotBeNull();
		body.Items.ShouldNotBeNull();
	}

	#endregion

	#region Tier 1 — Important

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task View_and_add_allow_same_status_updates_but_cannot_retarget_a_rule()
	{
		var created = await CreateSettingAsync();
		Client.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, $"{Permission.View},{Permission.Add}");

		var url = $"{BaseUrl}/{created.Id}";
		using var response = await Client.PutAsJsonAsync(url, created, JsonOptions);
		response.StatusCode.ShouldBe(HttpStatusCode.OK);
		created.EmployeeAttendanceStatusType = EmployeeAttendanceStatusType.HalfDayLeave;
		using var retarget = await Client.PutAsJsonAsync(url, created, JsonOptions);
		retarget.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		var saved = await Client.GetFromJsonAsync<AutomatedNotificationsSettingsDto>(url, JsonOptions);
		saved!.EmployeeAttendanceStatusType.ShouldBe(EmployeeAttendanceStatusType.Present);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Delete_Notification_Setting()
	{
		var created = await CreateSettingAsync();

		var response = await Client.DeleteAsync($"{BaseUrl}/{created.Id}");

		response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
	}

	#endregion

	#region Helpers

	[Theory]
	[InlineData(NotificationMethodType.SMS)]
	[InlineData(NotificationMethodType.PushNotification)]
	public async Task Reject_unavailable_delivery_channels(NotificationMethodType unsupported)
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		using var response = await Client.PostAsJsonAsync(BaseUrl, new AutomatedNotificationsSettingsDto
		{
			NotificationMethods = [NotificationMethodType.Email, unsupported]
		}, JsonOptions);
		response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
	}

	private async Task<AutomatedNotificationsSettingsDto> CreateSettingAsync()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var input = new AutomatedNotificationsSettingsDto
		{
			EmployeeAttendanceStatusType = EmployeeAttendanceStatusType.Present,
			NotificationMethods = new List<NotificationMethodType>
			{
				NotificationMethodType.Email,
			},
		};

		var response = await Client.PostAsJsonAsync(BaseUrl, input, JsonOptions);
		response.EnsureSuccessStatusCode();
		return await response.Content.ReadFromJsonAsync<AutomatedNotificationsSettingsDto>(JsonOptions)
			?? throw new InvalidOperationException("Failed to create notification setting");
	}

	#endregion
}
