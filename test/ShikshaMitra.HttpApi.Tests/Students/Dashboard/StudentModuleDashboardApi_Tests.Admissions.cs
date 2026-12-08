using System;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Xunit;
using P = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Students;

namespace ShikshaMitra.Students.Dashboard;

public partial class StudentModuleDashboardApi_Tests
{
	[Fact]
	public async Task Admin_admissions_dashboard_counts_match_owning_presets_before_pagination()
	{
		var id = await SeedAdminAsync();
		DashboardAcademicPath academicPath = null!;
		await WithTenantAsync(async services =>
		{
			academicPath = await CreateDashboardAcademicPathAsync(services);
			var item = await SeedCaseAsync(services, id, academicPath: academicPath);
			var applications = services.GetRequiredService<IRepository<AdmissionApplication, Guid>>();
			var application = await applications.GetAsync(item.ApplicationId);
			var workflows = services.GetRequiredService<IRepository<AdmissionWorkflowDefinition, Guid>>();
			var workflow = await workflows.GetAsync(application.WorkflowDefinitionId);
			workflow.Publish(id);
			await workflows.UpdateAsync(workflow, true);
			var offerings = services.GetRequiredService<IRepository<AdmissionOffering, Guid>>();
			var offering = await offerings.GetAsync(item.OfferingId);
			offering.ConfigureReferences(workflow.Id, null, application.FormDefinitionId);
			await offerings.UpdateAsync(offering, true);
			var stageDefinitions = services.GetRequiredService<IRepository<AdmissionWorkflowStageDefinition, Guid>>();
			var review = await stageDefinitions.InsertAsync(new AdmissionWorkflowStageDefinition(Guid.NewGuid(), workflow.Id,
				"REVIEW", "Document review", AdmissionWorkflowStageType.DocumentVerification, 1, true, false, null, null), true);
			await stageDefinitions.InsertAsync(new AdmissionWorkflowStageDefinition(Guid.NewGuid(), workflow.Id,
				"ASSESSMENT", "Entrance assessment", AdmissionWorkflowStageType.Assessment, 2, true, false, null, null), true);
			var inquiries = services.GetRequiredService<IRepository<AdmissionInquiry, Guid>>();
			AdmissionInquiry CreateInquiry() => new(Guid.NewGuid(), item.TenantId, Guid.NewGuid().ToString("N"),
				application.AdmissionCycleId, item.OfferingId, "Dashboard fixture", "9898989898", null, AdmissionInquirySource.WalkIn, null);
			var closed = CreateInquiry();
			closed.SetStatus(AdmissionInquiryStatus.NotInterested);
			var linked = CreateInquiry();
			var stagedInquiry = CreateInquiry();
			await inquiries.InsertManyAsync([CreateInquiry(), CreateInquiry(), closed, linked, stagedInquiry], true);
			var applicants = services.GetRequiredService<IRepository<AdmissionApplicant, Guid>>();
			var familyId = (await applicants.GetAsync(item.ApplicantId)).FamilyId;
			var pipelineApplicant = await applicants.InsertAsync(new AdmissionApplicant(Guid.NewGuid(), item.TenantId,
				familyId, "Pipeline fixture", null, null, null, null, null, Guid.NewGuid()), true);
			await applications.InsertAsync(new AdmissionApplication(Guid.NewGuid(), item.TenantId, Guid.NewGuid().ToString("N"),
				pipelineApplicant.Id, linked.Id, application.AdmissionCycleId, item.OfferingId, application.WorkflowDefinitionId,
				application.FormDefinitionId), true);
			var stagedApplicant = await applicants.InsertAsync(new AdmissionApplicant(Guid.NewGuid(), item.TenantId,
				familyId, "Stage fixture", null, null, null, null, null, Guid.NewGuid()), true);
			var stagedApplication = await applications.InsertAsync(new AdmissionApplication(Guid.NewGuid(), item.TenantId, Guid.NewGuid().ToString("N"),
				stagedApplicant.Id, stagedInquiry.Id, application.AdmissionCycleId, item.OfferingId, workflow.Id, application.FormDefinitionId), true);
			var instance = await services.GetRequiredService<IRepository<AdmissionApplicationWorkflowInstance, Guid>>().InsertAsync(
				new AdmissionApplicationWorkflowInstance(Guid.NewGuid(), item.TenantId, stagedApplication.Id, workflow.Id), true);
			var currentStage = await services.GetRequiredService<IRepository<AdmissionApplicationStageInstance, Guid>>().InsertAsync(
				new AdmissionApplicationStageInstance(Guid.NewGuid(), item.TenantId, instance.Id, review.Id, review.Code,
					review.Name, review.StageType, review.DisplayOrder, true), true);
			stagedApplication.SetCurrentStage(currentStage.Id);
			await applications.UpdateAsync(stagedApplication, true);
		});

		using var client = AdminClient(id, P.AdmissionInquiries.View, P.AdmissionApplications.View, ShikshaMitraSubModulePermissions.Enrollment);
		client.Timeout = TimeSpan.FromMinutes(4);
		var year = $"academicYearId={academicPath.YearId}";
		var narrow = $"{year}&boardId={academicPath.BoardId}&mediumId={academicPath.MediumId}&standardId={academicPath.StandardId}";
		foreach (var scope in new[] { year, narrow })
		{
			var response = await client.GetAsync($"{Root}/sections/admissions?{scope}");
			response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
			var section = (await response.Content.ReadFromJsonAsync<StudentModuleDashboardSectionDto>(JsonOptions))!;
			var inquiries = await client.GetFromJsonAsync<JsonElement>($"/api/student/enrollment/admissions/inquiries?{scope}&dashboardOpenOnly=true&maxResultCount=1");
			var pipeline = await client.GetFromJsonAsync<JsonElement>($"/api/student/enrollment/admissions/applications/pipeline?{scope}&maxResultCount=1");
			var open = section.Metrics.Single(metric => metric.Id == "openInquiries");
			open.Href.ShouldContain("dashboard=open-inquiries");
			open.Value.ShouldBe(2);
			open.Value.ShouldBe(inquiries.GetProperty("data").GetProperty("totalCount").GetInt32());
			var active = section.Metrics.Single(metric => metric.Id == "pipeline");
			active.Href.ShouldContain("dashboard=pipeline");
			active.Value.ShouldBe(2);
			active.Value.ShouldBe(pipeline.GetProperty("data").GetProperty("totalCount").GetInt32());
			section.PipelineStages.Single(stage => stage.Id == "unassigned").Value.ShouldBe(1);
			section.PipelineStages.Single(stage => stage.Label == "Document review").Value.ShouldBe(1);
			section.PipelineStages.Sum(stage => stage.Value).ShouldBe(active.Value);
			using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
			var workflow = payload.RootElement.GetProperty("admissionWorkflows").EnumerateArray().Single();
			workflow.GetProperty("name").GetString().ShouldBe("Dashboard");
			var stages = workflow.GetProperty("stages").EnumerateArray().ToArray();
			stages.Select(stage => stage.GetProperty("label").GetString()).ShouldBe(["Document review", "Entrance assessment"]);
			stages.Select(stage => stage.GetProperty("value").GetInt32()).ShouldBe([1, 0]);
		}
	}
}
