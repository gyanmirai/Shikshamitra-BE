using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Volo.Abp.Application.Dtos;

namespace ShikshaMitra.HR.ProfessionalManagement;

public partial class TeacherPerformancePilotApi_Tests
{
	[TeacherPilotPostgresFact]
	public async Task Concurrent_identical_first_cohort_save_commits_once_and_other_school_sees_no_records()
	{
		var school = await factory.SeedAsync();
		using var manager = As(school.Tenant, school.Mentor.User);
		using var sameManager = As(school.Tenant, school.Mentor.User);
		EnablePilot(school.Tenant);
		var input = CohortInput(school);
		factory.WriteProbe.PauseFirstCohortInsert();
		var first = manager.PutAsJsonAsync($"{Root}/cohort", input);
		Task<HttpResponseMessage>? concurrent = null;
		try
		{
			await factory.WriteProbe.Writing.WaitAsync(TimeSpan.FromSeconds(20));
			concurrent = sameManager.PutAsJsonAsync($"{Root}/cohort", input);
			await factory.WriteProbe.Contending.WaitAsync(TimeSpan.FromSeconds(20));
		}
		finally
		{
			factory.WriteProbe.Release();
		}
		using var accepted = await first;
		using var replay = await concurrent!;
		accepted.StatusCode.ShouldBe(HttpStatusCode.OK);
		replay.StatusCode.ShouldBe(HttpStatusCode.OK);
		var applied = (await accepted.Content.ReadFromJsonAsync<TeacherPilotCommandResult>())!;
		var duplicate = (await replay.Content.ReadFromJsonAsync<TeacherPilotCommandResult>())!;
		duplicate.ShouldBe(applied with { Replayed = true });

		var otherSchool = await factory.SeedAsync();
		EnablePilot(otherSchool.Tenant);
		using var otherManager = As(otherSchool.Tenant, otherSchool.Mentor.User);
		using var otherCohort = await otherManager.GetAsync($"{Root}/cohort");
		otherCohort.StatusCode.ShouldBe(HttpStatusCode.NoContent);
		var members = await otherManager.GetFromJsonAsync<PagedResultDto<TeacherPilotMemberDto>>($"{Root}/cohort/members");
		members!.TotalCount.ShouldBe(0);
	}

	[TeacherPilotPostgresFact]
	public async Task Failed_audit_write_rolls_back_goal_and_receipt_and_the_same_request_can_retry()
	{
		var school = await factory.SeedAsync();
		EnablePilot(school.Tenant);
		using var manager = As(school.Tenant, school.Mentor.User);
		using var teacher = As(school.Tenant, school.Teacher.User);
		var setup = await WriteAsync(manager, HttpMethod.Put, "/cohort", CohortInput(school));
		var member = await WriteAsync(manager, HttpMethod.Post, "/cohort/members", new TeacherPilotMemberInput
		{
			RequestId = Guid.NewGuid(), ExpectedRevision = setup.AppliedRevision,
			TeacherEmployeeId = school.Teacher.Staff, MentorEmployeeId = school.Mentor.Staff
		});
		var command = new TeacherGrowthInput
		{
			RequestId = Guid.NewGuid(), Operation = TeacherGrowthOperation.Propose, Date = school.Today,
			Text = "Try synthetic exit tickets", Action = "Prepare one question"
		};
		var path = $"/growth/{member.Id}/transition";
		factory.WriteProbe.FailAuditWrite();
		using var failed = await teacher.PostAsJsonAsync($"{Root}{path}", command);
		failed.StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
		(await GrowthAsync(teacher)).Items[0].Revision.ShouldBe(0);
		var retry = await WriteAsync(teacher, HttpMethod.Post, path, command);
		retry.Replayed.ShouldBeFalse();
		retry.AppliedRevision.ShouldBe(1);
		(await WriteAsync(teacher, HttpMethod.Post, path, command)).Replayed.ShouldBeTrue();
	}

	private void EnablePilot(Guid tenant)
	{
		var config = Factory.Services.GetRequiredService<IConfiguration>();
		config[$"TeacherPerformancePilot:Tenants:{tenant:D}:Mode"] = "Synthetic";
		config[$"TeacherPerformancePilot:Tenants:{tenant:D}:Coaching"] = "true";
		config[$"TeacherPerformancePilot:Tenants:{tenant:D}:Cpd"] = "true";
	}

	private static TeacherPilotCohortInput CohortInput(TeacherPerformancePilotApiFactory.PilotSchool school) => new()
	{
		RequestId = Guid.NewGuid(), AcademicYearId = school.Year, Name = "Synthetic release cohort",
		StartsOn = school.Today.AddDays(-5), EndsOn = school.Today.AddDays(5),
		CpdStartsOn = school.Today.AddMonths(-1), CpdEndsOn = school.Today.AddMonths(1),
		WorksheetReference = "Synthetic approved worksheet", WorksheetOfficerUserId = school.Mentor.User
	};
}
