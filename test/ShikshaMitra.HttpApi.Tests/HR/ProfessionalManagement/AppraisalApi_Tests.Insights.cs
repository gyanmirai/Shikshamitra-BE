using System;
using System.Collections.Concurrent;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore.Metadata;
using ShikshaMitra.HR.Reports;
using ShikshaMitra.Infrastructure.Data;
using System.Linq;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.HR.Dashboard;
using Volo.Abp.PermissionManagement;
using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using ShikshaMitra.Infrastructure.Traits;
using Shouldly;
using Xunit;

namespace ShikshaMitra.HR.ProfessionalManagement;

public partial class AppraisalApi_Tests
{
	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Insights_keep_distinct_cycles_and_aggregate_only_visible_reviews()
	{
		var (school, _) = await SetupAsync();
		using var manager = AppraisalClient(school, school.Successor.User);
		using var reviewer = AppraisalClient(school, school.Mentor.User);
		var input = Cycle(school);
		await PostAsync(manager, "/cycles", input);
		input.Name = "Earlier cycle";
		input.EndsOn = school.Today.AddDays(-1);
		await PostAsync(manager, "/cycles", input);
		var path = $"{Root}/insights?academicYearId={school.Year}";
		var report = (await manager.GetFromJsonAsync<AppraisalYearReportDto[]>(path))!.Single();
		report.Summary.Total.ShouldBe(2);
		report.Summary.Completed.ShouldBe(0);
		report.Summary.Overdue.ShouldBe(1);
		report.Summary.Average.ShouldBeNull();
		report.Departments.Single().Total.ShouldBe(2);
		report.Cycles.Select(x => x.Name).ShouldBe(new[] { "Earlier cycle", "Term review" });
		report.Cycles.Select(x => x.Overdue).ShouldBe(new[] { 1, 0 });
		var excluded = (await reviewer.GetFromJsonAsync<AppraisalYearReportDto[]>(path))!.Single();
		excluded.Summary.Total.ShouldBe(0);
		excluded.Cycles.ShouldBeEmpty();
		excluded.Departments.ShouldBeEmpty();
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Rubrics_are_school_scoped_and_deadlines_follow_the_current_actor()
	{
		var (school, _) = await SetupAsync();
		var (other, _) = await SetupAsync();
		await factory.InAsync(school.Tenant, async services =>
			await services.GetRequiredService<IPermissionGrantRepository>().InsertAsync(new PermissionGrant(
				Guid.NewGuid(), "HR.Dashboard.View", "U", school.Successor.User.ToString(), school.Tenant), true));
		using var manager = AppraisalClient(school, school.Successor.User);
		using var staff = AppraisalClient(school, school.Teacher.User);
		using var reviewer = AppraisalClient(school, school.Mentor.User);
		using var stranger = AppraisalClient(other, other.Successor.User);
		var input = Cycle(school);
		var rubric = new SaveRubricInput("શિક્ષણ", input.Criteria);
		var path = Root + "/rubrics";
		await PostAsync(staff, "/rubrics", rubric, HttpStatusCode.Forbidden);
		await PostAsync(manager, "/rubrics", rubric);
		await PostAsync(manager, "/rubrics", rubric, HttpStatusCode.Conflict);
		var saved = (await manager.GetFromJsonAsync<AppraisalRubricDto[]>(path))!.Single();
		saved.Criteria.Length.ShouldBe(2);
		(await stranger.GetFromJsonAsync<AppraisalRubricDto[]>(path))!.ShouldBeEmpty();
		(await stranger.DeleteAsync($"{path}/{saved.Id}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

		input.EndsOn = school.Today.AddDays(-1);
		await PostAsync(manager, "/cycles", input);
		(await manager.DeleteAsync($"{path}/{saved.Id}")).EnsureSuccessStatusCode();
		(await manager.GetFromJsonAsync<AppraisalRubricDto[]>(path))!.ShouldBeEmpty();
		var dashboard = await manager.GetFromJsonAsync<HRDashboardOverviewDto>("/api/hr/dashboard/overview");
		dashboard!.Capabilities.CanViewAppraisals.ShouldBeTrue();
		dashboard.Appraisal!.PendingCount.ShouldBe(1);
		dashboard.Appraisal.OverdueCount.ShouldBe(1);
		var deadlines = Root + "/deadlines";
		var context = factory.Services.GetRequiredService<IHttpContextAccessor>();
		var models = new ConcurrentQueue<IModel>();
		using (var reads = new SelectCommandCapture(string.Empty)
		{
			OnModel = model =>
			{
				if (context.HttpContext?.Request.Path == deadlines) models.Enqueue(model);
			}
		})
		{
			(await staff.GetFromJsonAsync<AppraisalDeadlineDto[]>(deadlines))!.Single().Overdue.ShouldBe(1);
			(await stranger.GetFromJsonAsync<AppraisalDeadlineDto[]>(deadlines))!.ShouldBeEmpty();
		}
		models.ShouldContain(model => model.FindEntityType(typeof(StaffAppraisal)) != null);
		foreach (var model in models.Distinct()) model.FindEntityType(typeof(HrReportRun)).ShouldBeNull();
		(await reviewer.GetFromJsonAsync<AppraisalDeadlineDto[]>(deadlines))!.ShouldBeEmpty();
		var id = (await ListAsync(staff, school)).Items.Single().Id;
		await PostAsync(staff, $"/reviews/{id}/reflect", new { expectedRevision = 1, reflection = "Term reflection" });
		(await staff.GetFromJsonAsync<AppraisalDeadlineDto[]>(deadlines))!.ShouldBeEmpty();
		(await reviewer.GetFromJsonAsync<AppraisalDeadlineDto[]>(deadlines))!.Single().Overdue.ShouldBe(1);
	}
}
