using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Infrastructure.Traits;
using Shouldly;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.HR.ProfessionalManagement;

public partial class AppraisalApi_Tests
{
	[TeacherPilotPostgresFact]
	[TestTier(TestTraits.Tiers.Extended)]
	public async Task Completed_insights_count_corrections_and_plans_without_reading_private_evidence()
	{
		var (school, resolver) = await SetupAsync();
		using var manager = AppraisalClient(school, school.Successor.User);
		var roster = await factory.AppraisalRosterAsync(school, 100);
		var template = Cycle(school);
		var now = DateTimeOffset.UtcNow;
		var evidence = new string('e', 900);
		await factory.InAsync(school.Tenant, async services =>
		{
			var subjects = roster.Select(x => x.EmployeeId).ToList();
			var staff = await services.GetRequiredService<IEmployeeRepository>().GetListAsync(e => subjects.Contains(e.Id));
			var cycles = services.GetRequiredService<IRepository<AppraisalCycle, Guid>>();
			var reviews = services.GetRequiredService<IRepository<StaffAppraisal, Guid>>();
			for (var batch = 0; batch < 23; batch++)
			{
				var cycle = new AppraisalCycle(Guid.NewGuid(), school.Tenant, school.Year, $"Review {batch}",
					template.StartsOn, template.EndsOn, template.Criteria);
				await cycles.InsertAsync(cycle);
				var rows = new List<StaffAppraisal>();
				foreach (var employee in staff)
				{
					var user = employee.UserId!.Value;
					var reviewer = school.Mentor.User;
					var managerId = school.Successor.User;
					var review = new StaffAppraisal(Guid.NewGuid(), cycle, employee.Id, school.Mentor.Staff, user,
						reviewer, managerId, now);
					review.Reflect(now, user, review.Revision, evidence);
					review.Review(now, reviewer, review.Revision, cycle, [new(3, evidence), new(4, evidence)],
						evidence, evidence, new(evidence, evidence, evidence, school.Today));
					review.Publish(now, managerId, review.Revision);
					var corrected = rows.Count % 2 == 0;
					review.Respond(now, user, review.Revision, corrected, evidence);
					if (corrected)
					{
						review.Resolve(now, resolver, review.Revision, cycle, evidence, [new(5, evidence), new(4, evidence)]);
						review.FollowUp(new HrSchoolTime(now, TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata")), reviewer, review.Revision, evidence, true, null);
					}
					rows.Add(review);
				}
				await reviews.InsertManyAsync(rows, autoSave: true);
			}
		});

		var before = factory.WriteProbe.NarrativeReads;
		await MeasureAsync("completed insights", 4, async () =>
		{
			var path = $"{Root}/insights?academicYearId={school.Year}";
			var result = (await manager.GetFromJsonAsync<AppraisalYearReportDto[]>(path))!.Single();
			result.Summary.Total.ShouldBe(2300);
			result.Summary.Completed.ShouldBe(2300);
			result.Summary.Average.ShouldBe(4m);
			result.Plans.ShouldBe(2300);
			result.CompletedPlans.ShouldBe(1150);
			result.Competencies.Length.ShouldBe(2);
			result.Competencies.All(c => c.Reviews == 2300 && c.Average == 4m).ShouldBeTrue();
		});
		var narrativeReads = factory.WriteProbe.NarrativeReads - before;
		output.WriteLine($"Commands reading evidence or workflow JSON {narrativeReads}");
		narrativeReads.ShouldBe(0);
	}
}
