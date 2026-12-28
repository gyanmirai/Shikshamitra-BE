using System;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Common.Responses;
using ShikshaMitra.Students.StudentEnrollments;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using ShikshaMitra.Students.StudentEnrollments.Onboarding;
using ShikshaMitra.Students.StudentRecords;
using Shouldly;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Students.Records;

public sealed partial class StudentRecordsApplicationPostgres_Tests
{
	[StudentRecordsApplicationPostgresFact]
	public async Task Record_postgres_retired_same_year_return_requests_leave_original_exit_intact()
	{
		Client.DefaultRequestHeaders.Add("__tenant", TenantId.ToString());
		var fixture = await SeedHistoricalStudentsAndTargetAsync(); var studentId = fixture.Students[0];
		using var reviewer = CreateClientAs(fixture.Reviewer); reviewer.DefaultRequestHeaders.Add("__tenant", TenantId.ToString());
		var legacy = await PostResultAsync<StudentLegacyOverrideDto>(Client, $"/api/students/records/directory/{studentId}/legacy-overrides",
			new RequestStudentLegacyOverrideDto { Reason = "Verified synthetic historical register for same-year return" });
		await PostResultAsync<StudentLegacyOverrideDto>(reviewer, $"/api/students/records/directory/legacy-overrides/{legacy.Id}/approve",
			new DecideStudentLegacyOverrideDto { ConcurrencyStamp = legacy.ConcurrencyStamp, Remarks = "Independent historical review" });
		var source = await InTenantAsync(async services => await services.GetRequiredService<IRepository<StudentEnrollment, Guid>>().GetAsync(x => x.StudentId == studentId));
		var policy = StudentRecordsPolicy.Starter(); policy.Changes["Status"].Mode = "Direct"; policy.Transitions.RosterRemovalTiming = "EffectiveDate";
		using var save = await Client.PutAsJsonAsync("/api/students/records/settings/draft", new SaveStudentRecordsSettingsDto { Policy = policy }, JsonOptions);
		save.StatusCode.ShouldBe(HttpStatusCode.OK, await save.Content.ReadAsStringAsync());
		var draft = (await save.Content.ReadFromJsonAsync<Result<StudentRecordsSettingsDto>>(JsonOptions))!.Data!;
		await PostResultAsync<StudentRecordsSettingsDto>(Client, "/api/students/records/settings/publish",
			new PublishStudentRecordsSettingsDto { ConcurrencyStamp = draft.ConcurrencyStamp! });
		using var owner = await Client.PutAsJsonAsync("/api/student/onboarding/settings/configurations", new SaveStudentOnboardingSettingsDto
		{
			AcademicYearId = fixture.SourceYear,
			ConfigurationJson = JsonSerializer.Serialize(new
			{
				readinessAccess = new { requireDocuments = false, checks = new[] { new { key = "identity", required = false }, new { key = "family", required = false }, new { key = "communication", required = false } } },
				onboardingProfiles = Array.Empty<object>(), grNumber = new { configurations = Array.Empty<object>() },
				divisionChange = new { configurations = Array.Empty<object>() }, rollNumber = new { assignmentMode = "manual", configurations = Array.Empty<object>() }
			})
		}, JsonOptions);
		owner.StatusCode.ShouldBe(HttpStatusCode.OK, await owner.Content.ReadAsStringAsync());
		using var exitAdmin = CreateClientAs(await CreateRetiredReturnExitAdminAsync());
		exitAdmin.DefaultRequestHeaders.Add("__tenant", TenantId.ToString());
		exitAdmin.Timeout = TimeSpan.FromMinutes(4);
		var today = AdmissionCycleWindowEvaluator.GetInstitutionDate(DateTime.UtcNow);
		var exit = new StudentRecordTransitionBatchInput { AcademicYearId = fixture.SourceYear, IdempotencyKey = "pg-before-return-" + studentId.ToString("N"),
			Items = [new() { StudentId = studentId, Outcome = "Withdraw", EffectiveDate = today, Reason = "Reviewed temporary school withdrawal" }] };
		var before = (await PostResultAsync<StudentRecordTransitionPreviewDto>(exitAdmin, Transitions + "/preview", exit)).Items.Single();
		before.Ready.ShouldBeTrue(); exit.Items[0].StudentConcurrencyStamp = before.StudentConcurrencyStamp; exit.Items[0].EnrollmentConcurrencyStamp = before.EnrollmentConcurrencyStamp;
		(await PostResultAsync<StudentRecordTransitionBatchResultDto>(exitAdmin, Transitions + "/batches", exit)).Items.Single().Status.ShouldBe("Applied");
		var request = new LegacyStudentReturnRequest
		{
			StudentId = studentId, Route = "ReuseProfile", TargetAcademicYearId = fixture.SourceYear,
			TargetStandardId = source.StandardId!.Value, TargetDivisionId = source.DivisionId!.Value, RollNumber = source.RollNumber,
			RollAssignmentMode = "manual", EffectiveDate = today, Reason = "Reviewed same-year school return", IdempotencyKey = "pg-return-race-" + studentId.ToString("N")
		};
		var responses = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => Client.PostAsJsonAsync(Transitions + "/returns", request, JsonOptions)));
		try
		{
			foreach (var response in responses) response.StatusCode.ShouldBeOneOf(HttpStatusCode.NotFound, HttpStatusCode.MethodNotAllowed);
			await InTenantAsync(async services =>
			{
				var enrollment = await services.GetRequiredService<IRepository<StudentEnrollment, Guid>>().GetAsync(x => x.StudentId == studentId && x.AcademicYearId == fixture.SourceYear);
				enrollment.IsActive.ShouldBeFalse();
				var student = await services.GetRequiredService<IStudentRepository>().GetAsync(studentId);
				student.Status.ShouldBe(StudentLifeCycleStatusEnum.Left);
				(await services.GetRequiredService<IRepository<StudentRecordRenewalCase, Guid>>().CountAsync(x => x.StudentId == studentId)).ShouldBe(0);
				return true;
			});
		}
		finally { foreach (var response in responses) response.Dispose(); }
	}
}
