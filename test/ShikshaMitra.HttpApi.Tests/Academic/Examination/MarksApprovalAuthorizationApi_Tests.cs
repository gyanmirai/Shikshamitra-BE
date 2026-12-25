using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using ShikshaMitra.Infrastructure.Auth;
using Shouldly;
using Xunit;
using MarksPermissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Academics.Examination_RecordMarks;

namespace ShikshaMitra.Academic.Examination;

[Collection(ApiTestCollection.Name)]
public sealed class MarksApprovalAuthorizationApi_Tests(ShikshaMitraApiTestFactory factory) : ShikshaMitraApiTestBase(factory)
{
	[Theory]
	[InlineData("marks/verify", MarksPermissions.Verify, "POST")]
	[InlineData("marks/request-changes", MarksPermissions.Verify, "POST")]
	[InlineData("marks/publish", MarksPermissions.Publish, "POST")]
	[InlineData("publish-marks", MarksPermissions.Publish, "PATCH")]
	[InlineData("marks/unlock", MarksPermissions.Unlock, "POST")]
	public async Task Marks_entry_grant_cannot_approve_marks(string action, string approvalGrant, string method)
	{
		var subjectId = Guid.NewGuid();
		var divisionId = Guid.NewGuid();
		var path = $"/api/academics/exams/{Guid.NewGuid():D}/{action}?subjectId={subjectId:D}&divisionId={divisionId:D}";
		Client.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
			string.Join(",", MarksPermissions.View, MarksPermissions.Add));
		using var denied = await SendAsync();
		denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden);

		Client.DefaultRequestHeaders.Remove(AlwaysGrantPermissionChecker.TestPermissionsHeader);
		Client.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
			string.Join(",", MarksPermissions.View, approvalGrant));
		using var authorized = await SendAsync();
		authorized.StatusCode.ShouldBe(HttpStatusCode.NotFound);

		async Task<HttpResponseMessage> SendAsync()
		{
			using var request = new HttpRequestMessage(new HttpMethod(method), path)
			{
				Content = JsonContent.Create(new { subjectId, divisionId, reviewerNote = "Correction", reason = "Correction" })
			};
			return await Client.SendAsync(request);
		}
	}
}
