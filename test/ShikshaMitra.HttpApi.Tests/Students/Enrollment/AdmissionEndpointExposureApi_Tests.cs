using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.HttpApi.Controllers.Student.Enrollment.Admissions;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.HttpApi.Tests.Students.Enrollment;

[Collection(ApiTestCollection.Name)]
[Trait("Module", "Students")]
[Trait("Tier", "Critical")]
public sealed class AdmissionEndpointExposureApi_Tests(AdmissionInquiryCaptchaApiTestFactory factory) : ShikshaMitraApiTestBase(factory), IClassFixture<AdmissionInquiryCaptchaApiTestFactory>
{
	[Fact]
	public void Only_the_supported_campus_service_has_conventional_admissions_actions()
	{
		var campusService = typeof(AdmissionCampusAppService);
		var admissionNamespace = campusService.Namespace!;
		var serviceTypes = Factory.Services.GetRequiredService<IActionDescriptorCollectionProvider>()
			.ActionDescriptors.Items.OfType<ControllerActionDescriptor>()
			.Select(action => action.ControllerTypeInfo.AsType())
			.Where(type => type.Assembly == campusService.Assembly &&
				(type.Namespace == admissionNamespace || type.Namespace?.StartsWith(admissionNamespace + ".", StringComparison.Ordinal) == true))
			.Distinct();

		Assert.Equal(campusService, Assert.Single(serviceTypes));
	}

	[Theory]
	[InlineData("/api/student/enrollment/admissions/workflows", ShikshaMitraSubmodulePermissions.Students.AdmissionWorkflows.View)]
	[InlineData("/api/app/admission-campus", ShikshaMitraSubmodulePermissions.Students.AdmissionOfferings.View)]
	public async Task Staff_reads_require_login_and_the_owning_view_permission(string path, string viewPermission)
	{
		using var anonymous = CreateAnonymousClient();
		anonymous.DefaultRequestHeaders.Add("__tenant", TestAuthHandler.TestTenantId);
		using var anonymousResponse = await anonymous.GetAsync(path);
		Assert.Equal(HttpStatusCode.Unauthorized, anonymousResponse.StatusCode);

		using var staff = Factory.CreateClient();
		staff.DefaultRequestHeaders.Add("__tenant", TestAuthHandler.TestTenantId);
		staff.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, "none");
		using var forbidden = await staff.GetAsync(path);
		Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

		staff.DefaultRequestHeaders.Remove(AlwaysGrantPermissionChecker.TestPermissionsHeader);
		staff.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, viewPermission);
		using var allowed = await staff.GetAsync(path);
		Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
	}

	[Fact]
	public async Task Staff_with_workflow_view_cannot_read_a_workflow_from_another_school()
	{
		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		var foreignSchool = Guid.NewGuid();
		var workflow = new AdmissionWorkflowDefinition(Guid.NewGuid(), foreignSchool, "Foreign workflow", "S1-FOREIGN");
		using (services.GetRequiredService<ICurrentTenant>().Change(foreignSchool))
		using (var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true))
		{
			await services.GetRequiredService<IRepository<AdmissionWorkflowDefinition, Guid>>().InsertAsync(workflow, true);
			await unit.CompleteAsync();
		}

		using var staff = Factory.CreateClient();
		staff.DefaultRequestHeaders.Add("__tenant", TestAuthHandler.TestTenantId);
		staff.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
			ShikshaMitraSubmodulePermissions.Students.AdmissionWorkflows.View);
		using var response = await staff.GetAsync($"/api/student/enrollment/admissions/workflows/{workflow.Id}");
		Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
	}

	[Fact]
	public async Task A_parent_can_open_and_submit_an_inquiry_with_a_public_link_without_login()
	{
		var offering = await SeedPublishedOfferingAsync();
		using var staff = Factory.CreateClient();
		staff.DefaultRequestHeaders.Add("__tenant", TestAuthHandler.TestTenantId);
		using var linkResponse = await staff.PostAsJsonAsync("/api/student/enrollment/admissions/public-inquiry-links",
			new CreateAdmissionPublicInquiryLinkDto
			{
				AdmissionCycleId = offering.AdmissionCycleId,
				InquiryFormDefinitionId = offering.InquiryFormDefinitionId,
				Name = "Public inquiry authorization test",
				Source = AdmissionInquirySource.Website
			});
		Assert.True(linkResponse.IsSuccessStatusCode, await linkResponse.Content.ReadAsStringAsync());
		var link = await linkResponse.Content.ReadFromJsonAsync<JsonElement>();
		var path = $"/api/public/admission-inquiries/{link.GetProperty("data").GetProperty("token").GetString()}";

		using var parent = CreateAnonymousClient();
		using var contextResponse = await parent.GetAsync($"{path}?offeringId={offering.Id}");
		Assert.True(contextResponse.IsSuccessStatusCode, await contextResponse.Content.ReadAsStringAsync());
		var context = Assert.IsType<PublicAdmissionInquiryContextDto>(
			await contextResponse.Content.ReadFromJsonAsync<PublicAdmissionInquiryContextDto>());
		Assert.Equal(offering.InquiryFormDefinitionId, context.Form?.Id);
		Assert.True(context.CaptchaRequired);
		Assert.Equal("configured-site-key", context.CaptchaSiteKey);

		var input = new SubmitPublicAdmissionInquiryDto
		{
			AdmissionOfferingId = offering.Id,
			BoardId = offering.BoardId,
			MediumId = offering.MediumId,
			StandardId = offering.StandardId,
			ExpectedInquiryFormId = context.Form!.Id,
			RequestId = Guid.NewGuid(),
			ConsentToContact = true,
			FormValues =
			[
				new() { FieldCode = "CHILD", ValueJson = "\"Test Student\"" },
				new() { FieldCode = "ADULT", ValueJson = "\"Test Parent\"" },
				new() { FieldCode = "PHONE", ValueJson = "\"9876543211\"" }
			]
		};
		using var missing = await parent.PostAsJsonAsync(path, input);
		Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
		parent.DefaultRequestHeaders.Add(PublicInquiryTurnstile.TokenHeader, "test-valid-token");
		using var submitted = await parent.PostAsJsonAsync(path, input);
		Assert.True(submitted.StatusCode == HttpStatusCode.Accepted, await submitted.Content.ReadAsStringAsync());
		var receipt = Assert.IsType<PublicAdmissionInquiryReceiptDto>(
			await submitted.Content.ReadFromJsonAsync<PublicAdmissionInquiryReceiptDto>());
		Assert.False(string.IsNullOrWhiteSpace(receipt.InquiryNumber));
	}

	private async Task<AdmissionOffering> SeedPublishedOfferingAsync()
	{
		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		var actorId = Guid.Parse(TestAuthHandler.TestUserId);
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
		using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: true);
		var now = DateTime.UtcNow;
		var cycle = new AdmissionCycle(Guid.NewGuid(), tenantId, "Public inquiry test", "S1-PERIOD",
			Factory.SeededAcademicYearId, now.Date.AddDays(-1), now.Date.AddDays(1));
		cycle.Publish(actorId, now);
		await services.GetRequiredService<IRepository<AdmissionCycle, Guid>>().InsertAsync(cycle, true);

		var forms = services.GetRequiredService<IRepository<AdmissionFormDefinition, Guid>>();
		var inquiry = new AdmissionFormDefinition(Guid.NewGuid(), tenantId, "Inquiry", "S1-INQUIRY",
			AdmissionFormLayoutType.SinglePage, purpose: AdmissionFormPurpose.Inquiry);
		var registration = new AdmissionFormDefinition(Guid.NewGuid(), tenantId, "Registration", "S1-REGISTRATION",
			AdmissionFormLayoutType.SinglePage, purpose: AdmissionFormPurpose.Registration);
		inquiry.Publish(actorId);
		registration.Publish(actorId);
		await forms.InsertAsync(inquiry, true);
		await forms.InsertAsync(registration, true);
		var section = new AdmissionFormSectionDefinition(Guid.NewGuid(), inquiry.Id, "INQUIRY", "Inquiry", 0, null);
		await services.GetRequiredService<IRepository<AdmissionFormSectionDefinition, Guid>>().InsertAsync(section, true);
		var fields = services.GetRequiredService<IRepository<AdmissionFormFieldDefinition, Guid>>();
		await fields.InsertManyAsync([
			new(Guid.NewGuid(), inquiry.Id, section.Id, "CHILD", "Student name", AdmissionFormFieldType.Text,
				AdmissionFormBindingType.System, "Applicant.Name", true, false, 0, null, null, null, null, null),
			new(Guid.NewGuid(), inquiry.Id, section.Id, "ADULT", "Father's name", AdmissionFormFieldType.Text,
				AdmissionFormBindingType.System, "Father.Name", true, false, 1, null, null, null, null, null),
			new(Guid.NewGuid(), inquiry.Id, section.Id, "PHONE", "Father's mobile", AdmissionFormFieldType.Phone,
				AdmissionFormBindingType.System, "Father.Mobile", true, false, 2, null, null, null, null, null)
		], true);

		var workflow = new AdmissionWorkflowDefinition(Guid.NewGuid(), tenantId, "Admission workflow", "S1-WORKFLOW");
		workflow.Publish(actorId);
		await services.GetRequiredService<IRepository<AdmissionWorkflowDefinition, Guid>>().InsertAsync(workflow, true);
		var offering = new AdmissionOffering(Guid.NewGuid(), tenantId, cycle.Id, null, Factory.SeededBoardId,
			Factory.SeededMediumId, Factory.SeededMediumStageId, Factory.SeededStandardId, "S1-OFFERING", true, null, null);
		offering.ConfigureReferences(workflow.Id, inquiry.Id, registration.Id);
		await services.GetRequiredService<IRepository<AdmissionOffering, Guid>>().InsertAsync(offering, true);
		await unit.CompleteAsync();
		return offering;
	}
}

public sealed class AdmissionInquiryCaptchaApiTestFactory : ShikshaMitraApiTestFactory
{
	protected override void ConfigureWebHost(IWebHostBuilder builder)
	{
		base.ConfigureWebHost(builder);
		builder.ConfigureAppConfiguration(configuration => configuration.AddInMemoryCollection(new Dictionary<string, string?>
		{
			["PublicInquiryTurnstile:SiteKey"] = "configured-site-key",
			["PublicInquiryTurnstile:SecretKey"] = "configured-secret",
			["PublicInquiryTurnstile:AllowedHostnames:0"] = "school.example.test"
		}));
		builder.ConfigureTestServices(services => services.AddHttpClient(PublicInquiryTurnstile.ClientName)
			.ConfigurePrimaryHttpMessageHandler(() => new CaptchaProviderHandler()));
	}

	private sealed class CaptchaProviderHandler : HttpMessageHandler
	{
		protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			var body = await request.Content!.ReadFromJsonAsync<JsonElement>(cancellationToken: cancellationToken);
			return new HttpResponseMessage(HttpStatusCode.OK)
			{
				Content = JsonContent.Create(new { success = body.GetProperty("response").GetString() == "test-valid-token", hostname = "school.example.test", action = PublicInquiryTurnstile.ActionName })
			};
		}
	}
}
