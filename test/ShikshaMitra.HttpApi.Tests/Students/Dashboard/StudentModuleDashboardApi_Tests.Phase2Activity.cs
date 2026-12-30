using System;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Students.StudentEnrollments;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using ShikshaMitra.Students.StudentEnrollments.Onboarding;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Xunit;
using P = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Students;

namespace ShikshaMitra.Students.Dashboard;

public partial class StudentModuleDashboardApi_Tests
{
	[Fact]
	public async Task Admin_activity_counts_distinct_inquiry_cohort_and_exact_preview_pages()
	{
		var id = await SeedAdminAsync();
		DashboardAcademicPath path = null!;
		Guid divisionId = Guid.Empty;
		await WithTenantAsync(async services =>
		{
			path = await CreateDashboardAcademicPathAsync(services, DateTime.UtcNow);
			var division = await CreateDashboardDivisionAsync(services, path.StandardId, "Activity");
			divisionId = division.Id;
			var setup = await SeedCaseAsync(services, id, division.Id, path);
			var applications = services.GetRequiredService<IRepository<AdmissionApplication, Guid>>();
			var directApplication = await applications.GetAsync(setup.ApplicationId);
			directApplication.Submit();
			await applications.UpdateAsync(directApplication, true);
			var offerings = services.GetRequiredService<IRepository<AdmissionOffering, Guid>>();
			var offering = await offerings.GetAsync(setup.OfferingId);
			offering.UpdateRouting(AdmissionTrack.Management, AdmissionEntryMode.Both, identityLocked: false);
			offering.ConfigureReferences(directApplication.WorkflowDefinitionId, null, directApplication.FormDefinitionId);
			await offerings.UpdateAsync(offering, true);
			await services.GetRequiredService<IRepository<AdmissionApplicationWorkflowInstance, Guid>>().InsertAsync(
				new AdmissionApplicationWorkflowInstance(Guid.NewGuid(), setup.TenantId, directApplication.Id, directApplication.WorkflowDefinitionId), true);
			var inquiries = services.GetRequiredService<IRepository<AdmissionInquiry, Guid>>();
			var inquiry = new AdmissionInquiry(Guid.NewGuid(), setup.TenantId, Guid.NewGuid().ToString("N"),
				directApplication.AdmissionCycleId, setup.OfferingId, "Activity test", "9898989898", null, AdmissionInquirySource.WalkIn, null)
				// PostgreSQL stores audited timestamps as timestamptz; the SQLite fixture stores raw DateTime values.
				{ CreationTime = DateTime.UtcNow };
			inquiry.SetStatus(AdmissionInquiryStatus.Converted);
			await inquiries.InsertAsync(inquiry, true);
			var family = new AdmissionFamily(Guid.NewGuid(), setup.TenantId, Guid.NewGuid().ToString("N"));
			await services.GetRequiredService<IRepository<AdmissionFamily, Guid>>().InsertAsync(family, true);
			var student = new Student(Guid.NewGuid(), setup.TenantId, "Linked", null, "Fixture", path.YearId,
				path.BoardId, path.MediumId, path.StageId, path.StandardId, null, status: StudentLifeCycleStatusEnum.New);
			await services.GetRequiredService<IStudentRepository>().InsertAsync(student, true);
			var applicant = new AdmissionApplicant(Guid.NewGuid(), setup.TenantId, family.Id, "Linked", null, "Fixture", null, null, null, student.Id);
			await services.GetRequiredService<IRepository<AdmissionApplicant, Guid>>().InsertAsync(applicant, true);
			var linked = new AdmissionApplication(Guid.NewGuid(), setup.TenantId, Guid.NewGuid().ToString("N"),
				applicant.Id, inquiry.Id, directApplication.AdmissionCycleId, setup.OfferingId,
				directApplication.WorkflowDefinitionId, directApplication.FormDefinitionId);
			linked.Submit();
			linked.Approve(id, null);
			await applications.InsertAsync(linked, true);
			var linkedSetup = new StudentOnboardingCase(Guid.NewGuid(), setup.TenantId, linked.Id, applicant.Id, student.Id,
				setup.OfferingId, path.YearId, path.BoardId, path.MediumId, path.StageId, path.StandardId,
				Guid.NewGuid().ToString(), null, DateTime.UtcNow.AddDays(5));
			await services.GetRequiredService<IRepository<StudentOnboardingCase, Guid>>().InsertAsync(linkedSetup, true);
			linked.FinalizeApprovedAdmission(student.Id, linkedSetup.Id, DateTime.UtcNow);
			await applications.UpdateAsync(linked, true);
		});
		using var client = AdminClient(id, ShikshaMitraModulePermissions.Students, ShikshaMitraSubModulePermissions.StudentDashboard,
			P.AdmissionInquiries.View, P.AdmissionApplications.View, ShikshaMitraSubModulePermissions.Enrollment,
			P.StudentOnboarding.View, ShikshaMitraSubModulePermissions.StudentOnboarding);
		var date = AdmissionReportCriteria.LocalDate(DateTime.UtcNow).ToString("yyyy-MM-dd");
		var scope = $"academicYearId={path.YearId}&boardId={path.BoardId}&mediumId={path.MediumId}&standardId={path.StandardId}&from={date}&to={date}&groupBy=day";
		var response = await client.GetAsync($"{Root}/admin/activity?{scope}&includeWorkflows=true");
		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
		var activity = await response.Content.ReadFromJsonAsync<JsonElement>();
		var metrics = activity.GetProperty("milestones").EnumerateArray().ToDictionary(x => x.GetProperty("id").GetString()!, x => x.GetProperty("value").GetInt32());
		metrics["newInquiries"].ShouldBe(1, activity.ToString());
		metrics["applicationsSubmitted"].ShouldBe(2, activity.ToString());
		metrics["admissionsFinalized"].ShouldBe(1, activity.ToString());
		metrics["setupCompleted"].ShouldBe(1, activity.ToString());
		var today = await client.GetFromJsonAsync<JsonElement>($"{Root}/admin/activity?{scope}&includeWorkflows=false&includeConversion=false");
		foreach (var key in new[] { "milestones", "buckets", "recent" })
			today.GetProperty(key).GetRawText().ShouldBe(activity.GetProperty(key).GetRawText());
		(today.TryGetProperty("conversion", out var omitted) && omitted.ValueKind != JsonValueKind.Null).ShouldBeFalse();
		var cohort = activity.GetProperty("conversion");
		cohort.GetProperty("inquiries").GetInt32().ShouldBe(1, activity.ToString());
		cohort.GetProperty("submitted").GetInt32().ShouldBe(1, activity.ToString());
		cohort.GetProperty("finalized").GetInt32().ShouldBe(1, activity.ToString());
		foreach (var metric in metrics)
		{
			var data = await client.GetFromJsonAsync<JsonElement>($"{Root}/admin/activity/{metric.Key}?{scope}&maxResultCount=1");
			data.GetProperty("totalCount").GetInt32().ShouldBe(metric.Value);
			if (metric.Value > 0) data.GetProperty("items").GetArrayLength().ShouldBe(1);
			var ownerPath = metric.Key switch
			{
				"newInquiries" => "/api/student/enrollment/admissions/inquiries?excludePostApplication=true",
				"setupCompleted" => "/api/student/onboarding?useCurrentPlacement=false",
				_ => "/api/student/enrollment/admissions/applications?decisionWorkspaceOnly=true"
			};
			var owner = await client.GetFromJsonAsync<JsonElement>($"{ownerPath}&{scope}&dashboardActivity={metric.Key}&activityFrom={date}&activityTo={date}");
			owner.GetProperty("data").GetProperty("totalCount").GetInt32().ShouldBe(metric.Value);
		}
		var all = await client.GetFromJsonAsync<JsonElement>($"{Root}/admin/activity/all?{scope}&maxResultCount=2&skipCount=2");
		all.GetProperty("totalCount").GetInt32().ShouldBe(metrics.Values.Sum());
		all.GetProperty("items").GetArrayLength().ShouldBe(2);
		var admissionsActivity = await client.GetFromJsonAsync<JsonElement>($"{Root}/admin/activity/all?{scope}&module=admissions");
		admissionsActivity.GetProperty("totalCount").GetInt32().ShouldBe(4);
		var stage = activity.GetProperty("workflows").EnumerateArray().Single().GetProperty("stages").EnumerateArray().Single();
		var pipeline = await client.GetFromJsonAsync<JsonElement>($"/api/student/enrollment/admissions/applications/pipeline?{scope}&dashboardUnassignedStage=true");
		stage.GetProperty("value").GetInt32().ShouldBe(pipeline.GetProperty("data").GetProperty("totalCount").GetInt32());
		var filtered = await client.GetFromJsonAsync<JsonElement>($"{Root}/admin/activity/newInquiries?{scope}&search=NoMatch");
		filtered.GetProperty("totalCount").GetInt32().ShouldBe(0);
		var narrowed = await client.GetFromJsonAsync<JsonElement>($"{Root}/admin/activity?{scope}&divisionId={divisionId}");
		var divisionMetrics = narrowed.GetProperty("milestones").EnumerateArray().ToDictionary(x => x.GetProperty("id").GetString()!, x => x.GetProperty("value").GetInt32());
		divisionMetrics["newInquiries"].ShouldBe(0);
		divisionMetrics["applicationsSubmitted"].ShouldBe(1);
		divisionMetrics["admissionsFinalized"].ShouldBe(0);
		divisionMetrics["setupCompleted"].ShouldBe(1);
		using var limited = AdminClient(id, ShikshaMitraModulePermissions.Students, ShikshaMitraSubModulePermissions.StudentDashboard,
			P.AdmissionInquiries.View, ShikshaMitraSubModulePermissions.Enrollment);
		var limitedActivity = await limited.GetFromJsonAsync<JsonElement>($"{Root}/admin/activity?{scope}");
		limitedActivity.GetProperty("milestones").EnumerateArray().Single().GetProperty("id").GetString().ShouldBe("newInquiries");
		(await limited.GetAsync($"{Root}/admin/activity/applicationsSubmitted?{scope}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
	}
}
