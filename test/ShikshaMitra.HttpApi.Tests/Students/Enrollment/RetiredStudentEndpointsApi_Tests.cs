using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc.ActionConstraints;
using Microsoft.AspNetCore.Mvc.ApiExplorer;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Infrastructure.Auth;
using Xunit;

namespace ShikshaMitra.HttpApi.Tests.Students.Enrollment;

[Collection(ApiTestCollection.Name)]
[Trait("Module", "Students")]
[Trait("Tier", "Critical")]
public sealed class RetiredStudentEndpointsApi_Tests(ShikshaMitraApiTestFactory factory)
{
	[Theory]
	[InlineData("POST", "/api/student/enrollment/admissions/intake-profiles")]
	[InlineData("PUT", "/api/student/enrollment/admissions/intake-profiles/{id}")]
	[InlineData("POST", "/api/student/enrollment/admissions/intake-setups")]
	[InlineData("PUT", "/api/student/enrollment/admissions/intake-setups/{id}")]
	[InlineData("POST", "/api/student/enrollment/admissions/intake-setups/{id}/archive")]
	[InlineData("POST", "/api/student/enrollment/admissions/intake-setups/{id}/restore")]
	[InlineData("POST", "/api/student/enrollment/admissions/applications/{id}/assign-counsellor")]
	[InlineData("POST", "/api/student/enrollment/admissions/applications/{id}/decision/review")]
	[InlineData("POST", "/api/student/enrollment/admissions/applications/{id}/enroll")]
	[InlineData("GET", "/api/student/enrollment/admissions/applications/{id}/enrollment-options")]
	[InlineData("POST", "/api/student/enrollment/admissions/applications/{id}/offer")]
	[InlineData("POST", "/api/student/enrollment/admissions/applications/{id}/offer/accept")]
	[InlineData("POST", "/api/student/enrollment/admissions/applications/{id}/offer/decline")]
	[InlineData("POST", "/api/student/enrollment/admissions/document-verification/applications/{applicationId}/stages/{stageInstanceId}/requirements/{code}/original")]
	[InlineData("POST", "/api/student/enrollment/admissions/document-verification/applications/{applicationId}/stages/{stageInstanceId}/requirements/{code}/waive")]
	[InlineData("GET", "/api/student/enrollment/admissions/eligibility/applications/{applicationId}/stages/{stageId}")]
	[InlineData("POST", "/api/student/enrollment/admissions/eligibility/applications/{applicationId}/stages/{stageId}/evaluate")]
	[InlineData("POST", "/api/student/enrollment/admissions/eligibility/applications/{applicationId}/stages/{stageId}/evaluations/{evaluationId}/exceptions")]
	[InlineData("POST", "/api/student/enrollment/admissions/eligibility/applications/{applicationId}/stages/{stageId}/exceptions/{exceptionId}/review")]
	[InlineData("GET", "/api/student/enrollment/admissions/eligibility/applications/{applicationId}/stages/{stageId}/history")]
	[InlineData("POST", "/api/student/enrollment/admissions/applications/{applicationId}/form-stages/{stageId}/sections/{sectionId}/verification")]
	[InlineData("GET", "/api/student/enrollment/admissions/offers/applications/{applicationId}/stages/{stageId}")]
	[InlineData("POST", "/api/student/enrollment/admissions/offers/applications/{applicationId}/stages/{stageId}/extend")]
	[InlineData("POST", "/api/student/enrollment/admissions/offers/applications/{applicationId}/stages/{stageId}/issue")]
	[InlineData("POST", "/api/student/enrollment/admissions/offers/applications/{applicationId}/stages/{stageId}/reissue")]
	[InlineData("POST", "/api/student/enrollment/admissions/offers/applications/{applicationId}/stages/{stageId}/respond")]
	[InlineData("POST", "/api/student/enrollment/admissions/offers/applications/{applicationId}/stages/{stageId}/withdraw")]
	[InlineData("POST", "/api/student/enrollment/admissions/payments/applications/{applicationId}/stages/{stageId}/transactions")]
	[InlineData("POST", "/api/student/enrollment/admissions/payments/applications/{applicationId}/stages/{stageId}/waive")]
	[InlineData("POST", "/api/student/enrollment/admissions/payments/transactions/{transactionId}/reverse")]
	[InlineData("POST", "/api/student/enrollment/admissions/payments/transactions/{transactionId}/review")]
	[InlineData("GET", "/api/student/enrollment/admissions/reviews/applications/{applicationId}/stages/{stageId}")]
	[InlineData("POST", "/api/student/enrollment/admissions/reviews/applications/{applicationId}/stages/{stageId}/assignment")]
	[InlineData("POST", "/api/student/enrollment/admissions/reviews/applications/{applicationId}/stages/{stageId}/draft")]
	[InlineData("GET", "/api/student/enrollment/admissions/reviews/applications/{applicationId}/stages/{stageId}/history")]
	[InlineData("POST", "/api/student/enrollment/admissions/reviews/applications/{applicationId}/stages/{stageId}/request-correction")]
	[InlineData("POST", "/api/student/enrollment/admissions/reviews/applications/{applicationId}/stages/{stageId}/submit")]
	[InlineData("POST", "/api/student/enrollment/admissions/assessments/attempts/{id}/review")]
	[InlineData("POST", "/api/student/enrollment/admissions/inquiries/{id}/assign")]
	[InlineData("POST", "/api/student/enrollment/admissions/inquiries/bulk/assign")]
	[InlineData("POST", "/api/app/student-onboarding-document/override/{caseId}")]
	[InlineData("POST", "/api/student/onboarding/{caseId}/documents/override")]
	[InlineData("POST", "/api/student/onboarding/{id}/workflow-documents/{stageId}/{code}/original")]
	[InlineData("POST", "/api/app/student-onboarding/{id}/assign-owner")]
	[InlineData("PUT", "/api/student/onboarding/{id}/owner")]
	[InlineData("PUT", "/api/students/records/list/{studentId}/status")]
	public async Task Retired_route_is_absent_from_runtime_and_discovery(string method, string path)
	{
		var actions = factory.Services.GetRequiredService<IActionDescriptorCollectionProvider>()
			.ActionDescriptors.Items.OfType<ControllerActionDescriptor>();
		Assert.DoesNotContain(actions, action =>
			Normalize(action.AttributeRouteInfo?.Template) == Normalize(path) &&
			(action.ActionConstraints?.OfType<HttpMethodActionConstraint>().Any(constraint =>
				constraint.HttpMethods.Contains(method, StringComparer.OrdinalIgnoreCase)) ?? false));

		var descriptions = factory.Services.GetRequiredService<IApiDescriptionGroupCollectionProvider>()
			.ApiDescriptionGroups.Items.SelectMany(group => group.Items);
		Assert.DoesNotContain(descriptions, description =>
			string.Equals(description.HttpMethod, method, StringComparison.OrdinalIgnoreCase) &&
			Normalize(description.RelativePath) == Normalize(path));

		using var client = factory.CreateClient();
		client.DefaultRequestHeaders.Add("__tenant", TestAuthHandler.TestTenantId);
		var concretePath = Regex.Replace(path, "\\{[^}]+\\}", _ => Guid.NewGuid().ToString("D"));
		using var request = new HttpRequestMessage(new HttpMethod(method), concretePath);
		using var response = await client.SendAsync(request);
		Assert.True(response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed,
			$"{method} {path} returned {(int)response.StatusCode}; the retired route must be unavailable.");
	}

	private static string Normalize(string? route) => Regex.Replace(route?.Trim('/') ?? string.Empty,
		"\\{([^}:]+):[^}]+\\}", "{$1}").ToLowerInvariant();
}
