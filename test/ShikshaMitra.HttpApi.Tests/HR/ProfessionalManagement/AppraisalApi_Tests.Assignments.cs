using System;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Common;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Infrastructure.Traits;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.TenantSettings.AcademicSetups;
using ShikshaMitra.TenantSettings.EducationBoards;
using Shouldly;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Domain.Repositories;
using Xunit;

namespace ShikshaMitra.HR.ProfessionalManagement;

public partial class AppraisalApi_Tests
{
	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Mixed_batch_rechecks_each_reviewers_stage_instead_of_sharing_the_managers_scope()
	{
		var (school, _) = await SetupAsync();
		using var manager = AppraisalClient(school, school.Successor.User);
		await PostAsync(manager, "/cycles", Cycle(school));
		var first = (await ListAsync(manager, school)).Items.Single();
		var subjects = await factory.AppraisalRosterAsync(school, 2);
		var reviewers = await factory.AppraisalReviewersAsync(school, 2);
		var mixed = subjects.Select((row, i) => row with { ReviewerId = reviewers[i] }).ToArray();
		await factory.InAsync(school.Tenant, async services =>
		{
			var user = (await services.GetRequiredService<IEmployeeRepository>().GetAsync(reviewers[1])).UserId!.Value;
			var scopes = services.GetRequiredService<IRepository<UserScopeAssignment, Guid>>();
			var stages = services.GetRequiredService<IRepository<EducationMediumStage, Guid>>();
			var existing = await scopes.GetAsync(x => x.UserId == user);
			var stage = await stages.GetAsync(existing.EducationMediumStageId!.Value);
			var another = await services.GetRequiredService<EducationMediumStageManager>().CreateAsync(stage.EducationMediumId, "Primary");
			await stages.InsertAsync(another, true);
			await scopes.DeleteAsync(existing, autoSave: true);
			await scopes.InsertAsync(new UserScopeAssignment(Guid.NewGuid(), school.Tenant, userId: user,
				educationMediumStageId: another.Id), autoSave: true);
		});
		await manager.PostAsJsonAsync($"{Root}/cycles/{first.CycleId}/assignments", new { assignments = mixed })
			.ShouldRejectAsync(AppraisalErrors.IneligibleAssignment);
		(await ListAsync(manager, school)).TotalCount.ShouldBe(1);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Appraisal_batches_reuse_frozen_terms_and_reject_duplicates_and_unauthorized_writes()
	{
		var (school, _) = await SetupAsync();
		var (other, _) = await SetupAsync();
		using var manager = AppraisalClient(school, school.Successor.User);
		using var reviewer = AppraisalClient(school, school.Mentor.User);
		using var foreign = AppraisalClient(other, other.Successor.User);
		var cycle = Cycle(school);
		cycle.ApprovalLevels = 3;
		await PostAsync(manager, "/cycles", cycle);
		var first = (await ListAsync(manager, school)).Items.Single();
		first.CanAddAssignments.ShouldBeTrue();
		first.IsHistorical.ShouldBeFalse();
		(await ListAsync(reviewer, school)).Items.Single().CanAddAssignments.ShouldBeFalse();
		var path = $"/cycles/{first.CycleId}/assignments";
		var roster = await factory.AppraisalRosterAsync(school, 2);
		var batch = new { assignments = roster.Take(1) };
		await PostAsync(manager, path, batch);
		await PostAsync(manager, path, batch, HttpStatusCode.Conflict);
		await PostAsync(manager, path, new { assignments = roster }, HttpStatusCode.Conflict);
		await PostAsync(manager, path, new { assignments = new[] { roster[1], roster[1] } }, HttpStatusCode.BadRequest);
		var remaining = new { assignments = roster.Skip(1) };
		using var denied = await reviewer.GetAsync($"{Root}/staff?academicYearId={school.Year}&excludeCycleId={first.CycleId}");
		await denied.ShouldDenyWithoutDataAsync("employeeId");
		await PostAsync(reviewer, path, remaining, HttpStatusCode.Forbidden);
		await PostAsync(foreign, path, remaining, HttpStatusCode.Forbidden);
		await PostAsync(manager, path, new { assignments = new[] { new AppraisalAssignmentInput(other.Teacher.Staff, school.Mentor.Staff) } },
			HttpStatusCode.Forbidden);
		var available = await manager.GetFromJsonAsync<PagedResultDto<AppraisalStaffDto>>(
			$"{Root}/staff?academicYearId={school.Year}&excludeCycleId={first.CycleId}");
		available!.Items.Select(x => x.Id).ShouldContain(roster[1].EmployeeId);
		available.Items.Select(x => x.Id).ShouldNotContain(roster[0].EmployeeId);
		var rows = (await ListAsync(manager, school)).Items;
		rows.Count.ShouldBe(2);
		rows.All(x => x.CycleId == first.CycleId && x.Revision == 1 && x.ApprovalLevels == 3).ShouldBeTrue();
	}

	[Theory]
	[InlineData(EmployeeStatusType.Left)]
	[InlineData(EmployeeStatusType.Retired)]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Departed_appraisal_history_is_read_only_for_independent_managers(EmployeeStatusType status)
	{
		var (school, _) = await SetupAsync();
		using var manager = AppraisalClient(school, school.Successor.User);
		using var reviewer = AppraisalClient(school, school.Mentor.User);
		using var employee = AppraisalClient(school, school.Teacher.User);
		await PostAsync(manager, "/cycles", Cycle(school));
		var row = (await ListAsync(manager, school)).Items.Single();
		var path = $"/reviews/{row.Id}";
		await PostAsync(employee, path + "/reflect", new { expectedRevision = 1, reflection = "Saved evidence" });
		await factory.InAsync(school.Tenant, async services =>
		{
			var staff = await services.GetRequiredService<EmployeeManager>().UpdateEmployeeStatusAsync(
				school.Teacher.Staff, status, "Exit", school.Today);
			await services.GetRequiredService<IEmployeeRepository>().UpdateAsync(staff, true);
		});
		var history = (await ListAsync(manager, school)).Items.Single();
		history.IsHistorical.ShouldBeTrue();
		history.CanAddAssignments.ShouldBeTrue();
		history.CanReassign.ShouldBeFalse();
		var detail = await manager.GetFromJsonAsync<AppraisalDetailDto>(Root + path);
		detail!.Reflection.ShouldBe("Saved evidence");
		detail.IsHistorical.ShouldBeTrue();
		detail.CanAddAssignments.ShouldBeTrue();
		detail.CanReassign.ShouldBeFalse();
		await PostAsync(manager, path + "/reassign", new { expectedRevision = 2, reviewerId = school.Mentor.Staff,
			reason = "New allocation" }, HttpStatusCode.Forbidden);
		using var denied = await reviewer.GetAsync(Root + path);
		await denied.ShouldDenyWithoutDataAsync("Saved evidence");
		(await ListAsync(employee, school)).TotalCount.ShouldBe(0);
		var roster = await factory.AppraisalRosterAsync(school, 1);
		await PostAsync(manager, $"/cycles/{row.CycleId}/assignments", new { assignments = roster });
		(await ListAsync(manager, school)).TotalCount.ShouldBe(2);
	}

	[TeacherPilotPostgresFact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Concurrent_appraisal_extensions_can_cross_one_hundred_without_duplicating_a_review()
	{
		var (school, _) = await SetupAsync();
		using var manager = AppraisalClient(school, school.Successor.User);
		var cycle = Cycle(school);
		var roster = await factory.AppraisalRosterAsync(school, 100);
		cycle.Assignments = [.. roster, .. cycle.Assignments];
		await PostAsync(manager, "/cycles", cycle, HttpStatusCode.BadRequest);
		cycle.Assignments = roster;
		await PostAsync(manager, "/cycles", cycle);
		var page = await ListAsync(manager, school);
		page.TotalCount.ShouldBe(100);
		var cycleId = page.Items.First().CycleId;
		var batch = new { assignments = Cycle(school).Assignments };
		await RaceAsync(manager, $"/cycles/{cycleId}/assignments", "INSERT INTO \"AppStaffAppraisals\"", batch, batch);
		var last = await manager.GetFromJsonAsync<PagedResultDto<AppraisalSummaryDto>>(
			$"{Root}/reviews?academicYearId={school.Year}&cycleId={cycleId}&skipCount=100");
		last!.TotalCount.ShouldBe(101);
		last.Items.Single().CycleId.ShouldBe(cycleId);
	}
}
