using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.HR.Reports;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using ShikshaMitra.TenantSettings.AcademicSetups;
using ShikshaMitra.TenantSettings.AcademicYears;
using Shouldly;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;
using PolicyPermissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR.Policies;

namespace ShikshaMitra.HR.Policies;

[Collection(ApiTestCollection.Name), TestModule(TestTraits.Modules.HR)]
public class HrPolicyDefaultAuthorityApi_Tests(HrOperationalTableApiTestFactory factory)
	: ShikshaMitraApiTestBase(factory), IClassFixture<HrOperationalTableApiTestFactory>
{
	[Theory, TestTier(TestTraits.Tiers.Critical)]
	[InlineData("attendance")]
	[InlineData("payroll")]
	public async Task Ordinary_edits_and_reviewed_default_promotion_keep_their_existing_grants(string kind)
	{
		var (yearId, calendarId) = await CreateYearAndCalendarAsync();
		var url = $"/api/hr/{kind}/policies";
		using var adder = WithGrants(PolicyPermissions.Add);
		using var editor = WithGrants(PolicyPermissions.Edit, PolicyPermissions.PreviewImpact);
		using var setter = WithGrants(PolicyPermissions.SetDefault, PolicyPermissions.PreviewImpact);

		var incumbent = await CreatePolicyAsync(Client, url, yearId, calendarId, "Existing default", isDefault: true);
		var alternative = await CreatePolicyAsync(adder, url, yearId, calendarId, "Alternative");
		alternative.IsDefault.ShouldBeFalse();
		using var edit = await editor.PutAsJsonAsync($"{url}/{alternative.Id}", PolicyBody(yearId, calendarId, "Edited alternative"), JsonOptions);
		edit.StatusCode.ShouldBe(HttpStatusCode.OK, await edit.Content.ReadAsStringAsync());

		using var previewResponse = await setter.PostAsJsonAsync("/api/hr/policies/impact-preview", new HrPolicyImpactPreviewRequestDto
		{
			AcademicYearId = yearId, PolicyType = kind, PolicyId = alternative.Id, Action = "set-default"
		}, JsonOptions);
		previewResponse.StatusCode.ShouldBe(HttpStatusCode.OK, await previewResponse.Content.ReadAsStringAsync());
		var preview = (await previewResponse.Content.ReadFromJsonAsync<HrPolicyImpactPreviewDto>(JsonOptions))!;
		preview.ConfirmationToken.ShouldNotBeNullOrWhiteSpace();
		using var request = new HttpRequestMessage(HttpMethod.Post, $"{url}/{alternative.Id}/set-default");
		request.Headers.Add(HrPolicyImpactConfirmationService.HeaderName, preview.ConfirmationToken);
		using var result = await setter.SendAsync(request);
		result.StatusCode.ShouldBe(HttpStatusCode.OK, await result.Content.ReadAsStringAsync());

		using var defaultEdit = await editor.PutAsJsonAsync($"{url}/{alternative.Id}",
			PolicyBody(yearId, calendarId, "Edited default", isDefault: true), JsonOptions);
		defaultEdit.StatusCode.ShouldBe(HttpStatusCode.OK, await defaultEdit.Content.ReadAsStringAsync());
		var policies = (await Client.GetFromJsonAsync<PagedResultDto<PolicyResponse>>($"{url}?academicYearId={yearId}", JsonOptions))!;
		policies.Items.Single(policy => policy.IsDefault).Id.ShouldBe(alternative.Id);
		policies.Items.Single(policy => policy.Id == alternative.Id).Name.ShouldBe("Edited default");
		policies.Items.Single(policy => policy.Id == incumbent.Id).IsDefault.ShouldBeFalse();
	}

	[Theory, TestTier(TestTraits.Tiers.Critical)]
	[InlineData("attendance")]
	[InlineData("payroll")]
	public async Task Creating_or_changing_a_default_requires_the_default_grant(string kind)
	{
		var (yearId, calendarId) = await CreateYearAndCalendarAsync();
		var url = $"/api/hr/{kind}/policies";
		using var adder = WithGrants(PolicyPermissions.Add, PolicyPermissions.PreviewImpact);
		using var defaultAdder = WithGrants(PolicyPermissions.Add, PolicyPermissions.PreviewImpact, PolicyPermissions.SetDefault);
		using var editor = WithGrants(PolicyPermissions.Edit, PolicyPermissions.PreviewImpact);

		using var deniedCreate = await adder.PostAsJsonAsync(url, PolicyBody(yearId, calendarId, "Unapproved default", isDefault: true), JsonOptions);
		deniedCreate.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		var incumbent = await CreatePolicyAsync(defaultAdder, url, yearId, calendarId, "Approved default", isDefault: true);
		var alternative = await CreatePolicyAsync(adder, url, yearId, calendarId, "Alternative");

		using var deniedPromotion = await editor.PutAsJsonAsync($"{url}/{alternative.Id}",
			PolicyBody(yearId, calendarId, "Unapproved promotion", isDefault: true), JsonOptions);
		deniedPromotion.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		using var deniedDemotion = await editor.PutAsJsonAsync($"{url}/{incumbent.Id}",
			PolicyBody(yearId, calendarId, "Unapproved demotion"), JsonOptions);
		deniedDemotion.StatusCode.ShouldBe(HttpStatusCode.Forbidden);

		var policies = (await Client.GetFromJsonAsync<PagedResultDto<PolicyResponse>>($"{url}?academicYearId={yearId}", JsonOptions))!;
		policies.TotalCount.ShouldBe(2);
		policies.Items.Single(policy => policy.IsDefault).ShouldBe(incumbent);
		policies.Items.Single(policy => policy.Id == alternative.Id).ShouldBe(alternative);
	}

	private HttpClient WithGrants(params string[] grants)
	{
		var client = Factory.CreateClient();
		client.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, string.Join(",", grants));
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestRolesHeader, "Teacher");
		return client;
	}

	private static object PolicyBody(Guid yearId, Guid calendarId, string name, bool isDefault = false) =>
		new { AcademicYearId = yearId, WorkCalendarPolicyId = calendarId, Name = name, Status = "active", IsDefault = isDefault };

	private async Task<PolicyResponse> CreatePolicyAsync(HttpClient client, string url, Guid yearId, Guid calendarId,
		string name, bool isDefault = false)
	{
		using var response = await client.PostAsJsonAsync(url, PolicyBody(yearId, calendarId, name, isDefault), JsonOptions);
		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
		return (await response.Content.ReadFromJsonAsync<PolicyResponse>(JsonOptions))!;
	}

	private async Task<(Guid YearId, Guid CalendarId)> CreateYearAndCalendarAsync()
	{
		Guid yearId;
		var start = DateTime.UtcNow.Date.AddDays(-1);
		var end = start.AddYears(1);
		using (var scope = Factory.Services.CreateScope())
		using (scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId)))
		using (var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true))
		{
			var year = await scope.ServiceProvider.GetRequiredService<AcademicYearManager>().CreateAsync(
				$"Default policy {Guid.NewGuid():N}", start, end);
			await scope.ServiceProvider.GetRequiredService<IRepository<AcademicYear, Guid>>().InsertAsync(year, true);
			yearId = year.Id;
			await unit.CompleteAsync();
		}

		using var response = await Client.PostAsJsonAsync("/api/hr/work-calendar-policies", new CreateUpdateWorkCalendarPolicyDto
		{
			AcademicYearId = yearId, Name = "Default policy calendar", Status = "active", WeeklyOffPattern = "sunday",
			EffectiveFrom = start, EffectiveTo = end
		}, JsonOptions);
		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
		var calendar = (await response.Content.ReadFromJsonAsync<WorkCalendarPolicyDto>(JsonOptions))!;
		return (yearId, calendar.Id);
	}

	private sealed record PolicyResponse(Guid Id, string Name, bool IsDefault, int Version);
}
