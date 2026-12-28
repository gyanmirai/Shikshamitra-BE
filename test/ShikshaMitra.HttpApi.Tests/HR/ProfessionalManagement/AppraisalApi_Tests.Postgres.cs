using System;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.Infrastructure.Traits;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Permissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR.Appraisal;

namespace ShikshaMitra.HR.ProfessionalManagement;

public partial class TeacherPerformancePilotApiFactory
{
	internal async Task<AppraisalAssignmentInput[]> AppraisalRosterAsync(PilotSchool school, int count)
	{
		var assignments = new AppraisalAssignmentInput[count];
		await InAsync(school.Tenant, async services =>
		{
			var teacher = await services.GetRequiredService<IEmployeeRepository>().GetAsync(school.Teacher.Staff);
			var stage = await services.GetRequiredService<IRepository<EmployeeOrganizationAssignment, Guid>>()
				.GetAsync(a => a.EmployeeId == teacher.Id);
			for (var i = 0; i < count; i++)
			{
				var person = await AddStaffAsync($"Staff{i:000}", i + 10, services, school.Tenant,
					teacher.RoleId, stage.EducationMediumStageId, school.Today, Permissions.Self);
				assignments[i] = new(person.Staff, school.Mentor.Staff);
			}
		});
		return assignments;
	}
}

public partial class AppraisalApi_Tests
{
	[TeacherPilotPostgresFact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Concurrent_launch_and_competing_transitions_commit_exactly_one_result()
	{
		var (school, _) = await SetupAsync();
		using var manager = AppraisalClient(school, school.Successor.User);
		using var staff = AppraisalClient(school, school.Teacher.User);
		using var reviewer = AppraisalClient(school, school.Mentor.User);
		var originalRevision = await PayrollRevisionAsync(school.Tenant);
		originalRevision.ShouldNotBe(Guid.Empty);
		await RaceAsync(manager, "/cycles", "INSERT INTO \"AppAppraisalCycles\"", Cycle(school), Cycle(school));
		var review = (await ListAsync(staff, school)).Items.Single();
		var path = $"/reviews/{review.Id}";
		const string update = "UPDATE \"AppStaffAppraisals\"";
		await RaceAsync(staff, path + "/reflect", update, new { expectedRevision = 1, reflection = "A" },
			new { expectedRevision = 1, reflection = "B" });
		var detail = await staff.GetFromJsonAsync<AppraisalDetailDto>(Root + path);
		detail!.Reflection.ShouldBeOneOf("A", "B");
		detail.Revision.ShouldBe(2);
		await PostAsync(reviewer, path + "/review", new
		{
			expectedRevision = 2, ratings = new[] { new AppraisalRating(3, "Notes"), new AppraisalRating(4, "Samples") },
			feedback = "Discussed", developmentPlan = "Follow up"
		});
		await PostAsync(manager, path + "/publish", new { expectedRevision = 3 });
		await RaceAsync(staff, path + "/respond", update, new { expectedRevision = 4, dispute = false },
			new { expectedRevision = 4, dispute = true, response = "Review second term" });
		var result = await staff.GetFromJsonAsync<AppraisalDetailDto>(Root + path);
		result!.Status.ShouldBeOneOf("Acknowledged", "Disputed");
		result.History.Length.ShouldBe(5);
		result.Revision.ShouldBe(5);
		(await PayrollRevisionAsync(school.Tenant)).ShouldBe(originalRevision);
	}

	private async Task<Guid> PayrollRevisionAsync(Guid tenantId)
	{
		var revision = Guid.Empty;
		await factory.InAsync(tenantId, async services =>
			revision = await services.GetRequiredService<IPayrollInputRevisionStore>().ReadAsync());
		return revision;
	}

	private async Task RaceAsync(HttpClient client, string path, string prefix, object first, object second)
	{
		factory.WriteProbe.RacePair(prefix);
		var responses = await Task.WhenAll(client.PostAsJsonAsync(Root + path, first), client.PostAsJsonAsync(Root + path, second));
		using var a = responses[0];
		using var b = responses[1];
		responses.Select(r => r.StatusCode).Order().ToArray().ShouldBe(new[] { HttpStatusCode.OK, HttpStatusCode.Conflict }, path);
	}

	[TeacherPilotPostgresFact]
	[TestTier(TestTraits.Tiers.Extended)]
	public async Task School_size_launch_and_paged_reads_stay_within_the_interactive_budget()
	{
		var (school, _) = await SetupAsync();
		using var manager = AppraisalClient(school, school.Successor.User);
		var input = Cycle(school);
		input.Assignments = await factory.AppraisalRosterAsync(school, 100);
		var sequence = 0;
		await MeasureAsync("launch", 1, async () =>
		{
			input.Name = $"Term {++sequence}";
			await PostAsync(manager, "/cycles", input);
		});
		var first = (await ListAsync(manager, school)).Items.First();
		foreach (var path in new[] { "/years", "/deadlines", $"/insights?academicYearId={school.Year}", $"/staff?academicYearId={school.Year}&search=Staff",
			$"/reviews?academicYearId={school.Year}&status=AwaitingReflection&search=Staff&skipCount=50",
			$"/reviews/{first.Id}" })
		{
			await MeasureAsync(path.Split('?')[0], 4, async () =>
			{
				using var response = await manager.GetAsync(Root + path);
				response.StatusCode.ShouldBe(HttpStatusCode.OK);
			});
		}

		// The report should read each year once regardless of the number of reviews.
		var (small, _) = await SetupAsync();
		using var smallManager = AppraisalClient(small, small.Successor.User);
		await PostAsync(smallManager, "/cycles", Cycle(small));
		await ReadReportAsync(smallManager, small.Year, 1);
		var single = await ReadReportAsync(smallManager, small.Year, 1);
		var large = await ReadReportAsync(manager, school.Year, sequence * 100);
		output.WriteLine($"Insights SQL commands for one review {single}, {sequence * 100} reviews {large}.");
		large.ShouldBeLessThanOrEqualTo(single + 1);

		async Task<int> ReadReportAsync(HttpClient client, Guid year, int expected)
		{
			var before = factory.WriteProbe.Commands;
			var reports = await client.GetFromJsonAsync<AppraisalYearReportDto[]>($"{Root}/insights?academicYearId={year}");
			var commands = factory.WriteProbe.Commands - before;
			var report = reports!.Single();
			report.Summary.Total.ShouldBe(expected);
			report.Summary.Average.ShouldBeNull();
			report.Cycles.Sum(x => x.Total).ShouldBe(expected);
			report.Departments.Sum(x => x.Total).ShouldBe(expected);
			return commands;
		}
	}

	private async Task MeasureAsync(string operation, int concurrency, Func<Task> request)
	{
		async Task<double> TimedAsync()
		{
			var start = Stopwatch.GetTimestamp();
			await request();
			return Stopwatch.GetElapsedTime(start).TotalMilliseconds;
		}
		var cold = await TimedAsync();
		await request();
		await request();
		var before = factory.WriteProbe.Commands;
		var samples = new double[20];
		for (var i = 0; i < samples.Length; i += concurrency)
		{
			var batch = await Task.WhenAll(Enumerable.Range(0, concurrency).Select(_ => TimedAsync()));
			batch.CopyTo(samples, i);
		}
		Array.Sort(samples);
		output.WriteLine($"{operation}: cold={cold:F1}ms warmups=2 n=20 concurrency={concurrency} " +
			$"p50={samples[9]:F1} p95={samples[18]:F1} p99={samples[19]:F1}ms commands/request={(factory.WriteProbe.Commands - before) / 20d:F1}");
		samples[18].ShouldBeLessThan(1000, operation);
	}
}
