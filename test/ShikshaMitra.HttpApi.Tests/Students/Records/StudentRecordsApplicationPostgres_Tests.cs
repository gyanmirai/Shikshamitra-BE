using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Common.Responses;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Students.StudentEnrollments;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using ShikshaMitra.Students.StudentEnrollments.Onboarding;
using ShikshaMitra.Students.StudentRecords;
using ShikshaMitra.TenantSettings.AcademicSetups;
using ShikshaMitra.TenantSettings.AcademicSetups.EducationBoards;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.EducationMediums;
using ShikshaMitra.TenantSettings.Standards;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;
using Xunit.Abstractions;

namespace ShikshaMitra.Students.Records;

[Trait("Database", "PostgreSQL")]
public sealed partial class StudentRecordsApplicationPostgres_Tests(StudentRecordsApplicationPostgresTestFactory factory, ITestOutputHelper output)
	: ShikshaMitraApiTestBase(factory), IClassFixture<StudentRecordsApplicationPostgresTestFactory>
{
	private const string Transitions = "/api/students/records/transitions";
	private static readonly Guid TenantId = Guid.Parse(TestAuthHandler.TestTenantId);

	[StudentRecordsApplicationPostgresFact]
	public async Task Record_postgres_retired_promotions_reject_concurrent_new_requests_without_mutating_enrollments()
	{
		Client.DefaultRequestHeaders.Add("__tenant", TenantId.ToString());
		var fixture = await SeedHistoricalStudentsAndTargetAsync();
		using var reviewer = CreateClientAs(fixture.Reviewer); reviewer.DefaultRequestHeaders.Add("__tenant", TenantId.ToString());
		foreach (var student in fixture.Students)
		{
			var requested = await PostResultAsync<StudentLegacyOverrideDto>(Client, $"/api/students/records/directory/{student}/legacy-overrides",
				new RequestStudentLegacyOverrideDto { Reason = "Verified synthetic historical school register for provider concurrency test" });
			var approved = await PostResultAsync<StudentLegacyOverrideDto>(reviewer, $"/api/students/records/directory/legacy-overrides/{requested.Id}/approve",
				new DecideStudentLegacyOverrideDto { ConcurrencyStamp = requested.ConcurrencyStamp, Remarks = "Reviewed historical enrollment evidence" });
			approved.Status.ShouldBe("Approved");
		}
		var policy = StudentRecordsPolicy.Starter(); policy.Changes["Placement"].Mode = "Direct";
		await PublishPolicyFixtureAsync(policy);
		string NumberingConfiguration(string status, bool active) => JsonSerializer.Serialize(new
			{
				readinessAccess = new { }, onboardingProfiles = Array.Empty<object>(), grNumber = new { configurations = Array.Empty<object>() }, divisionChange = new { configurations = Array.Empty<object>() },
				rollNumber = new { assignmentMode = "automatic", configurations = new[] { new { id = "pg-records-roll", status, isActive = active, version = 1, boardMode = "all", mediumMode = "all", stageMode = "all", classMode = "all", divisionMode = "all", startingNumber = 40, numberingScope = "class-division", arrangeBy = "studentName", arrangeType = "ascending", preserveExisting = true, midYearHandling = "next-available" } } }
			});
		using var numberingDraftResponse = await Client.PutAsJsonAsync("/api/student/onboarding/settings/configurations", new SaveStudentOnboardingSettingsDto
		{
			AcademicYearId = fixture.TargetYear, ConfigurationJson = NumberingConfiguration("draft", false)
		}, JsonOptions);
		numberingDraftResponse.StatusCode.ShouldBe(HttpStatusCode.OK, await numberingDraftResponse.Content.ReadAsStringAsync());
		var numberingDraft = (await numberingDraftResponse.Content.ReadFromJsonAsync<Result<StudentOnboardingSettingsDto>>(JsonOptions))!.Data!;
		numberingDraft.ConcurrencyStamp.ShouldNotBeNullOrWhiteSpace();
		using var numbering = await Client.PutAsJsonAsync("/api/student/onboarding/settings/configurations", new SaveStudentOnboardingSettingsDto
		{
			AcademicYearId = fixture.TargetYear, ConcurrencyStamp = numberingDraft.ConcurrencyStamp,
			ConfigurationJson = NumberingConfiguration("published", true)
		}, JsonOptions);
		numbering.StatusCode.ShouldBe(HttpStatusCode.OK, await numbering.Content.ReadAsStringAsync());
		// The accepted roll contract starts each division at 1; retained legacy
		// startingNumber=40 metadata does not override the owning reader's rule.
		var capturedRule = await InTenantAsync(services => services.GetRequiredService<StudentOnboardingRollRuleReader>()
			.CaptureAsync(fixture.Students[0], fixture.TargetYear, fixture.TargetStandard, fixture.TargetDivision));
		using (var effectiveRule = JsonDocument.Parse(capturedRule))
		{
			effectiveRule.RootElement.GetProperty("id").GetString().ShouldBe("pg-records-roll");
			effectiveRule.RootElement.GetProperty("status").GetString().ShouldBe("published");
			effectiveRule.RootElement.GetProperty("assignmentMode").GetString().ShouldBe("automatic");
			effectiveRule.RootElement.GetProperty("startingNumber").GetInt32().ShouldBe(1);
			effectiveRule.RootElement.GetProperty("numberingScope").GetString().ShouldBe("class-division");
		}
		var commands = fixture.Students.Select(id => new StudentRecordTransitionBatchInput
		{
			AcademicYearId = fixture.SourceYear, IdempotencyKey = "pg-records-" + id.ToString("N"),
			Items = [new() { StudentId = id, Outcome = "Promote", TargetAcademicYearId = fixture.TargetYear, TargetStandardId = fixture.TargetStandard,
				TargetDivisionId = fixture.TargetDivision, RollAssignmentMode = "automatic", EffectiveDate = AdmissionCycleWindowEvaluator.GetInstitutionDate(DateTime.UtcNow), Reason = "Reviewed annual target placement" }]
		}).ToArray();
		var before = await InTenantAsync(async services =>
		{
			var students = await services.GetRequiredService<IStudentRepository>().GetListAsync(s => Enumerable.Contains(fixture.Students, s.Id));
			return students.ToDictionary(s => s.Id, s => (s.AcademicYearId, s.GrNumber, s.ConcurrencyStamp));
		});
		var responses = await Task.WhenAll(commands.Select(command => Client.PostAsJsonAsync(Transitions + "/batches", command, JsonOptions)));
		try
		{
			foreach (var response in responses)
			{
				response.IsSuccessStatusCode.ShouldBeFalse(await response.Content.ReadAsStringAsync());
				(await response.Content.ReadAsStringAsync()).ShouldContain("Students:Records:InvalidTransition");
			}
			await InTenantAsync(async services =>
			{
				var students = await services.GetRequiredService<IStudentRepository>().GetListAsync(s => Enumerable.Contains(fixture.Students, s.Id));
				foreach (var student in students) (student.AcademicYearId, student.GrNumber, student.ConcurrencyStamp).ShouldBe(before[student.Id]);
				(await services.GetRequiredService<IRepository<StudentEnrollment, Guid>>().CountAsync(e => Enumerable.Contains(fixture.Students, e.StudentId) && e.AcademicYearId == fixture.TargetYear)).ShouldBe(0);
				var keys = commands.Select(command => command.IdempotencyKey).ToArray();
				(await services.GetRequiredService<IRepository<StudentRecordTransitionBatch, Guid>>().CountAsync(b => Enumerable.Contains(keys, b.IdempotencyKey))).ShouldBe(0);
				return true;
			});
		}
		finally { foreach (var response in responses) response.Dispose(); }
	}

	private async Task<Fixture> SeedHistoricalStudentsAndTargetAsync() => await InTenantAsync<Fixture>(async services =>
	{
		var years = services.GetRequiredService<IRepository<AcademicYear, Guid>>();
		var sourceBoard = await services.GetRequiredService<IRepository<EducationBoard, Guid>>().GetAsync(factory.SeededBoardId);
		var sourceYear = await years.GetAsync(sourceBoard.AcademicYearId);
		var sourceDivision = await services.GetRequiredService<DivisionManager>().CreateAsync(factory.SeededStandardId, "Records PG source", 30);
		await services.GetRequiredService<IRepository<Division, Guid>>().InsertAsync(sourceDivision, true);
		var targetYear = await services.GetRequiredService<AcademicYearManager>().CreateAsync("Records PG " + Guid.NewGuid().ToString("N"), sourceYear.StartDate.AddYears(1), sourceYear.EndDate.AddYears(1));
		await years.InsertAsync(targetYear, true);
		var board = await services.GetRequiredService<EducationBoardManager>().CreateAsync(targetYear.Id, EducationBoardType.CBSE);
		await services.GetRequiredService<IRepository<EducationBoard, Guid>>().InsertAsync(board, true);
		var medium = await services.GetRequiredService<EducationMediumManager>().CreateAsync(board.Id, "Records PG English");
		await services.GetRequiredService<IRepository<EducationMedium, Guid>>().InsertAsync(medium, true);
		var stage = await services.GetRequiredService<EducationMediumStageManager>().CreateAsync(medium.Id, "Records PG Primary");
		await services.GetRequiredService<IRepository<EducationMediumStage, Guid>>().InsertAsync(stage, true);
		var standard = await services.GetRequiredService<StandardManager>().CreateAsync(stage.Id, "Records PG Target", 6, null);
		await services.GetRequiredService<IRepository<Standard, Guid>>().InsertAsync(standard, true);
		var division = await services.GetRequiredService<DivisionManager>().CreateAsync(standard.Id, "Records PG seat", 1);
		await services.GetRequiredService<IRepository<Division, Guid>>().InsertAsync(division, true);
		var reviewerId = Guid.NewGuid(); await services.GetRequiredService<IRepository<IdentityUser, Guid>>().InsertAsync(new IdentityUser(reviewerId, "records-pg-reviewer", "records-pg-reviewer@example.test", TenantId), true);
		await services.GetRequiredService<IRepository<UserScopeAssignment, Guid>>().InsertAsync(new UserScopeAssignment(Guid.NewGuid(), TenantId, userId: reviewerId, description: "Isolated provider reviewer"), true);
		var studentIds = new[] { Guid.NewGuid(), Guid.NewGuid() };
		for (var index = 0; index < studentIds.Length; index++)
		{
			var student = new Student(studentIds[index], TenantId, index == 0 ? "Asha" : "Bhavya", null, "Provider", sourceYear.Id, sourceBoard.Id, factory.SeededMediumId,
				factory.SeededMediumStageId, factory.SeededStandardId, sourceDivision.Id, status: StudentLifeCycleStatusEnum.Enrolled);
			student.AssignGrNumber("PG-RECORDS-" + index); student.AssignRollNo(index + 1);
			await services.GetRequiredService<IStudentRepository>().InsertAsync(student, true);
			await services.GetRequiredService<IRepository<StudentEnrollment, Guid>>().InsertAsync(StudentEnrollment.Create(Guid.NewGuid(), TenantId, student.Id, sourceYear.Id, student.StandardId, student.DivisionId, index + 1), true);
		}
		return new(sourceYear.Id, targetYear.Id, standard.Id, division.Id, reviewerId, studentIds);
	});
	private async Task<T> PostResultAsync<T>(HttpClient client, string url, object input)
	{
		using var response = await client.PostAsJsonAsync(url, input, JsonOptions);
		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
		return (await response.Content.ReadFromJsonAsync<Result<T>>(JsonOptions))!.Data!;
	}
	private Task<Guid> PublishPolicyFixtureAsync(StudentRecordsPolicy policy) => InTenantAsync(async services =>
	{
		var configurations = services.GetRequiredService<IRepository<StudentRecordsConfiguration, Guid>>();
		var configuration = await configurations.FindAsync(row => row.TenantId == TenantId && row.AcademicYearId == null);
		if (configuration == null)
			configuration = await configurations.InsertAsync(new StudentRecordsConfiguration(Guid.NewGuid(), TenantId, null, policy.ToJson()), true);
		else
			configuration.SaveDraft(policy.ToJson());
		var version = new StudentRecordsPolicyVersion(Guid.NewGuid(), TenantId, configuration.Id, null, configuration.PublishedVersionNumber + 1, policy.ToJson());
		await services.GetRequiredService<IRepository<StudentRecordsPolicyVersion, Guid>>().InsertAsync(version, true);
		configuration.Publish(version.Id);
		await configurations.UpdateAsync(configuration, true);
		return version.Id;
	});

	private async Task<T> InTenantAsync<T>(Func<IServiceProvider, Task<T>> action)
	{
		using var scope = factory.Services.CreateScope();
		using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(TenantId);
		using var work = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(new AbpUnitOfWorkOptions { IsTransactional = true }, requiresNew: true);
		var result = await action(scope.ServiceProvider); await work.CompleteAsync(); return result;
	}
	private sealed record Fixture(Guid SourceYear, Guid TargetYear, Guid TargetStandard, Guid TargetDivision, Guid Reviewer, Guid[] Students);
}
