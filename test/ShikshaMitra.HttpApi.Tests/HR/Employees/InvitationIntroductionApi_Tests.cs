using System;
using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using Shouldly;
using Xunit;
using HRPermissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR;

namespace ShikshaMitra.HR.Employees.Onboarding;

[Collection(ApiTestCollection.Name)]
[TestModule(TestTraits.Modules.HR)]
[TestTier(TestTraits.Tiers.Critical)]
public class InvitationIntroductionApi_Tests(ShikshaMitraApiTestFactory factory) : ShikshaMitraApiTestBase(factory)
{
	private const string Url = "/api/hr/notifications/invitation-introduction";
	private const string View = HRPermissions.Notification.View + "," + HRPermissions.Employee_EmployeeOnboarding.View;
	private const string Write = View + "," + HRPermissions.Notification.Add + "," + HRPermissions.Employee_EmployeeOnboarding.Edit;

	[Fact]
	public async Task Edit_Roundtrip_Preserves_Plain_Text_And_Allows_Reset()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		Client.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, Write);
		foreach (var text in new[] { " Our team welcomes you & your family. ", string.Empty })
		{
			using var saved = await Client.PutAsJsonAsync(Url, new { introduction = text }, JsonOptions);
			saved.StatusCode.ShouldBe(HttpStatusCode.OK);
			var current = await GetAndReadAsync<InvitationIntroductionDto>(Url);
			current.Introduction.ShouldBe(text.Trim());
		}
	}

	[Theory]
	[InlineData(View)]
	[InlineData(View + "," + HRPermissions.Notification.Add)]
	[InlineData(View + "," + HRPermissions.Employee_EmployeeOnboarding.Edit)]
	public async Task Both_Write_Grants_Are_Required(string grants)
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		Client.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, grants);
		using var read = await Client.GetAsync(Url);
		read.StatusCode.ShouldBe(HttpStatusCode.OK);
		using var write = await Client.PutAsJsonAsync(Url, new { introduction = "Changed" }, JsonOptions);
		write.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
	}

	[Theory]
	[InlineData(HRPermissions.Notification.View)]
	[InlineData(HRPermissions.Employee_EmployeeOnboarding.View)]
	public async Task Both_View_Grants_Are_Required(string grants)
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		Client.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, grants);
		using var read = await Client.GetAsync(Url);
		read.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
	}

	[Theory]
	[InlineData("<a>link</a>")]
	[InlineData("visit example.test")]
	[InlineData("First line\nSecond line")]
	public async Task Rejects_Markup_Links_And_Controls(string text)
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		using var write = await Client.PutAsJsonAsync(Url, new { introduction = text }, JsonOptions);
		write.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
	}

	[Fact]
	public async Task Host_Cannot_Edit_Or_Read_School_Message()
	{
		Client.DefaultRequestHeaders.Add(TestAuthHandler.TestTenantIdHeader, "host");
		using var read = await Client.GetAsync(Url);
		using var write = await Client.PutAsJsonAsync(Url, new { introduction = "Changed" }, JsonOptions);
		(read.StatusCode, write.StatusCode).ShouldBe((HttpStatusCode.Forbidden, HttpStatusCode.Forbidden));
	}
}
