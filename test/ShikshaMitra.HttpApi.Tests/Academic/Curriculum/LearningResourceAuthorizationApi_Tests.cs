using System;
using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using ShikshaMitra.Academic.Syllabus;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using Shouldly;
using Xunit;

namespace ShikshaMitra.Academic.Curriculum;

[Collection(ApiTestCollection.Name)]
[TestModule(TestTraits.Modules.Academic)]
public class LearningResourceAuthorizationApi_Tests(ShikshaMitraApiTestFactory factory) : ShikshaMitraApiTestBase(factory)
{
	[Theory]
	[InlineData(ShikshaMitraSubmodulePermissions.Academics.CurriculumManagement_SubjectAssignment.View, HttpStatusCode.Forbidden)]
	[InlineData(ShikshaMitraSubmodulePermissions.Academics.CurriculumManagement_Resources.View, HttpStatusCode.OK)]
	public async Task Listing_Requires_Resource_View_Permission(string grant, HttpStatusCode expected)
	{
		using var client = Factory.CreateClient();
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestTenantIdHeader, TestAuthHandler.TestTenantId);
		client.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, grant);
		using var response = await client.GetAsync("/api/academic/learning-resources");
		response.StatusCode.ShouldBe(expected, await response.Content.ReadAsStringAsync());
	}

	[Fact]
	public async Task Resource_View_Grant_Cannot_Publish()
	{
		using var client = Factory.CreateClient();
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestTenantIdHeader, TestAuthHandler.TestTenantId);
		client.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
			ShikshaMitraSubmodulePermissions.Academics.CurriculumManagement_Resources.View);
		using var response = await client.PostAsJsonAsync($"/api/academic/learning-resources/{Guid.NewGuid():D}/publish",
			new LearningResourceReviewDto(), JsonOptions);
		response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
	}
}
