using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Infrastructure.Traits;
using ShikshaMitra.Security.UserScope;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Permissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR.Appraisal;

namespace ShikshaMitra.HR.ProfessionalManagement;

public partial class TeacherPerformancePilotApiFactory
{
	internal async Task<Guid[]> AppraisalReviewersAsync(PilotSchool school, int count)
	{
		var reviewers = new List<Guid>();
		await InAsync(school.Tenant, async services =>
		{
			var mentor = await services.GetRequiredService<IEmployeeRepository>().GetAsync(school.Mentor.Staff);
			var stage = await services.GetRequiredService<IRepository<EmployeeOrganizationAssignment, Guid>>()
				.GetAsync(a => a.EmployeeId == mentor.Id);
			var scopes = services.GetRequiredService<IRepository<UserScopeAssignment, Guid>>();
			for (var i = 0; i < count; i++)
			{
				var reviewer = await AddStaffAsync($"Reviewer{i:000}", i + 500, services, school.Tenant,
					mentor.RoleId, stage.EducationMediumStageId, school.Today, Permissions.Review);
				reviewers.Add(reviewer.Staff);
				if (i % 2 == 0) continue;
				await scopes.DeleteAsync(s => s.UserId == reviewer.User, autoSave: true);
				await scopes.InsertAsync(new UserScopeAssignment(Guid.NewGuid(), school.Tenant,
					userId: reviewer.User, educationMediumStageId: stage.EducationMediumStageId), autoSave: true);
			}
		});
		return reviewers.ToArray();
	}
}

public partial class AppraisalApi_Tests
{
	[TeacherPilotPostgresFact]
	[TestTier(TestTraits.Tiers.Extended)]
	public async Task Mixed_reviewer_appraisal_batches_use_bounded_scope_reads()
	{
		var (school, _) = await SetupAsync();
		using var manager = AppraisalClient(school, school.Successor.User);
		var reviewers = await factory.AppraisalReviewersAsync(school, 10);
		var subjects = await factory.AppraisalRosterAsync(school, 100);
		var mixed = new { assignments = subjects.Select((row, i) => row with { ReviewerId = reviewers[i % reviewers.Length] }).ToArray() };
		var sequence = 0;
		async Task<string> StartCycleAsync()
		{
			var cycle = Cycle(school);
			cycle.Name = $"Batch {++sequence}";
			using var response = await manager.PostAsJsonAsync(Root + "/cycles", cycle);
			response.EnsureSuccessStatusCode();
			var launch = await response.Content.ReadFromJsonAsync<AppraisalResultDto>();
			return $"/cycles/{launch!.Id}/assignments";
		}

		// Warm the same endpoint and all participants' permission lookups before comparing query counts.
		await PostAsync(manager, await StartCycleAsync(), mixed);
		var singleReviewer = await StartCycleAsync();
		// Include stage resolution in both runs. A school-wide reviewer would skip those queries entirely.
		var single = new { assignments = subjects.Select(row => row with { ReviewerId = reviewers[1] }).ToArray() };
		var before = factory.WriteProbe.Commands;
		await PostAsync(manager, singleReviewer, single);
		var singleQueries = factory.WriteProbe.Commands - before;
		var paths = new Queue<string>();
		for (var i = 0; i < 23; i++) paths.Enqueue(await StartCycleAsync());
		before = factory.WriteProbe.Commands;
		await MeasureAsync("add 100 staff across 10 reviewers", 1, () => PostAsync(manager, paths.Dequeue(), mixed));
		var mixedQueries = (factory.WriteProbe.Commands - before) / 23d;
		output.WriteLine($"Commands per batch with one reviewer {singleQueries}, ten reviewers {mixedQueries:F1}.");
		mixedQueries.ShouldBeLessThanOrEqualTo(singleQueries + 5);
		(await ListAsync(manager, school)).TotalCount.ShouldBe(25 * 101);
	}
}
