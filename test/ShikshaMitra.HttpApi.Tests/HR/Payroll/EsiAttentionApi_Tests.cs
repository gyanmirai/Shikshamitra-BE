using System;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.HR.Payroll.Statutory;
using ShikshaMitra.Infrastructure.Auth;
using Shouldly;
using Xunit;
using Permissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR.PayrollManagement_SettingsStatutorySchemes;

namespace ShikshaMitra.HR.Payroll;

[Collection(ApiTestCollection.Name)]
public class EsiAttentionApi_Tests(EsiHistoricalTestFactory factory)
	: ShikshaMitraApiTestBase(factory), IClassFixture<EsiHistoricalTestFactory>
{
	private const string Url = "/api/payroll/statutory-schemes/esi/attention";
	private const string December = Url + "?monthYear=12-2026";

	[Fact]
	public async Task Attention_requires_view_and_live_payroll_scope()
	{
		using var anonymous = CreateAnonymousClient();
		(await anonymous.GetAsync(December)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
		using var denied = Factory.CreateClient();
		denied.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, "__none__");
		(await denied.GetAsync(December)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		using var unscoped = Factory.CreateClient();
		unscoped.DefaultRequestHeaders.Add(TestAuthHandler.TestUserIdHeader, Guid.NewGuid().ToString());
		unscoped.DefaultRequestHeaders.Add(TestAuthHandler.TestRolesHeader, "staff");
		unscoped.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, Permissions.View);
		await unscoped.GetAsync(December).ShouldRejectAsync(
			HRErrorCodes.TakeAttendanceMediumStageOutOfScope, HttpStatusCode.Forbidden);
	}

	[Theory]
	[InlineData("")]
	[InlineData("?monthYear=2026-12")]
	[InlineData("?monthYear=13-2026")]
	[InlineData("?monthYear=12-0000")]
	public async Task Attention_requires_a_valid_payroll_month(string query)
	{
		(await Client.GetAsync(Url + query)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
	}

	[Fact]
	public async Task View_only_response_contains_no_payroll_rows_or_activation_evidence()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		Client.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, Permissions.View);
		var response = await Client.GetAsync(December);
		response.StatusCode.ShouldBe(HttpStatusCode.OK);
		var body = await response.Content.ReadFromJsonAsync<JsonElement>();
		body.EnumerateObject().Select(x => x.Name).Order().ShouldBe(
			new[] { "employeesNeedingAttention", "hasEarningClassificationIssue" });
		body.Deserialize<EsiAttentionDto>(JsonOptions).ShouldNotBeNull();
	}
}
