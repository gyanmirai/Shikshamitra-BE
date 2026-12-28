using System;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using ShikshaMitra.Common.Responses;
using ShikshaMitra.Security.UserScope;
using Volo.Abp.Identity;
using ShikshaMitra.Students.StudentEnrollments;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using ShikshaMitra.Students.StudentRecords;
using Shouldly;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Students.Records;

public sealed partial class StudentRecordsApplicationPostgres_Tests
{
	[StudentRecordsApplicationPostgresFact]
	public async Task Record_postgres_retired_fresh_admission_returns_create_no_new_journeys()
	{
		Client.Timeout = TimeSpan.FromMinutes(4);
		Client.DefaultRequestHeaders.Add("__tenant", TenantId.ToString());
		var fixture = await SeedHistoricalStudentsAndTargetAsync();
		await InTenantAsync(async services =>
		{
			foreach (var studentId in fixture.Students)
				await services.GetRequiredService<IRepository<StudentAdditionalDetail, Guid>>().InsertAsync(new(studentId, TenantId,
					new DateTimeOffset(2016, 1, 12, 0, 0, 0, TimeSpan.Zero), GenderEnum.Female, null, "PG-RETURN-" + studentId.ToString("N"), null, null), true);
			return true;
		});
		using var reviewer = CreateClientAs(fixture.Reviewer);
		reviewer.Timeout = TimeSpan.FromMinutes(4);
		reviewer.DefaultRequestHeaders.Add("__tenant", TenantId.ToString());
		foreach (var studentId in fixture.Students)
		{
			var legacy = await PostResultAsync<StudentLegacyOverrideDto>(Client, $"/api/students/records/directory/{studentId}/legacy-overrides",
				new RequestStudentLegacyOverrideDto { Reason = "Synthetic historical register for Admission return concurrency" });
			await PostResultAsync<StudentLegacyOverrideDto>(reviewer, $"/api/students/records/directory/legacy-overrides/{legacy.Id}/approve",
				new DecideStudentLegacyOverrideDto { ConcurrencyStamp = legacy.ConcurrencyStamp, Remarks = "Independent historical review" });
		}
		var policy = StudentRecordsPolicy.Starter();
		policy.Changes["Status"].Mode = "Direct";
		policy.Transitions.RosterRemovalTiming = "EffectiveDate";
		using var save = await Client.PutAsJsonAsync("/api/students/records/settings/draft", new SaveStudentRecordsSettingsDto { Policy = policy }, JsonOptions);
		save.StatusCode.ShouldBe(HttpStatusCode.OK, await save.Content.ReadAsStringAsync());
		var draft = (await save.Content.ReadFromJsonAsync<Result<StudentRecordsSettingsDto>>(JsonOptions))!.Data!;
		await PostResultAsync<StudentRecordsSettingsDto>(Client, "/api/students/records/settings/publish",
			new PublishStudentRecordsSettingsDto { ConcurrencyStamp = draft.ConcurrencyStamp! });
		using var exitAdmin = CreateClientAs(await CreateRetiredReturnExitAdminAsync());
		exitAdmin.DefaultRequestHeaders.Add("__tenant", TenantId.ToString());
		exitAdmin.Timeout = TimeSpan.FromMinutes(4);
		var today = AdmissionCycleWindowEvaluator.GetInstitutionDate(DateTime.UtcNow);
		foreach (var studentId in fixture.Students)
		{
			var exit = new StudentRecordTransitionBatchInput
			{
				AcademicYearId = fixture.SourceYear, IdempotencyKey = "pg-admission-exit-" + studentId.ToString("N"),
				Items = [new() { StudentId = studentId, Outcome = "Withdraw", EffectiveDate = today, Reason = "Reviewed temporary withdrawal" }]
			};
			var preview = (await PostResultAsync<StudentRecordTransitionPreviewDto>(exitAdmin, Transitions + "/preview", exit)).Items.Single();
			preview.Ready.ShouldBeTrue(string.Join("; ", preview.Issues.Select(x => x.Code)));
			exit.Items[0].StudentConcurrencyStamp = preview.StudentConcurrencyStamp;
			exit.Items[0].EnrollmentConcurrencyStamp = preview.EnrollmentConcurrencyStamp;
			(await PostResultAsync<StudentRecordTransitionBatchResultDto>(exitAdmin, Transitions + "/batches", exit)).Items.Single().Status.ShouldBe("Applied");
		}
		foreach (var mode in new[] { AdmissionEntryMode.Inquiry, AdmissionEntryMode.DirectRegistration })
		{
			var studentId = fixture.Students[mode == AdmissionEntryMode.Inquiry ? 0 : 1];
			var offering = await SeedAdmissionReturnConcurrencyOfferingAsync(fixture, mode,
				includeFinalDecision: mode == AdmissionEntryMode.DirectRegistration);
			using var availabilityResponse = await Client.GetAsync($"/api/student/enrollment/admissions/offerings/{offering.Id}/availability");
			availabilityResponse.StatusCode.ShouldBe(HttpStatusCode.OK, await availabilityResponse.Content.ReadAsStringAsync());
			var availability = (await availabilityResponse.Content.ReadFromJsonAsync<Result<AdmissionOfferingAvailabilityDto>>(JsonOptions))!.Data!;
			availability.IsAvailable.ShouldBeTrue(await availabilityResponse.Content.ReadAsStringAsync());
			var before = await ReadAdmissionReturnSourceRowsAsync(studentId);
			var request = new LegacyStudentReturnRequest
			{
				StudentId = studentId, Route = "FreshApplication", TargetAcademicYearId = fixture.SourceYear,
				AdmissionOfferingId = offering.Id, EffectiveDate = today, Reason = "Reviewed Admission return",
				IdempotencyKey = "pg-admission-return-" + studentId.ToString("N"),
				Registration = new() { GuardianFirstName = "Provider", GuardianLastName = "Guardian", GuardianMobile = mode == AdmissionEntryMode.Inquiry ? "9876543210" : "9876543211" },
				Inquiry = mode == AdmissionEntryMode.Inquiry ? new() { Source = AdmissionInquirySource.WalkIn, SourceDetail = "Returning family visit" } : null
			};
			var otherRequest = JsonSerializer.Deserialize<LegacyStudentReturnRequest>(JsonSerializer.Serialize(request))!;
			otherRequest.IdempotencyKey += "-other";
			var responses = await Task.WhenAll(new[] { request, otherRequest }.Select(input => Client.PostAsJsonAsync(Transitions + "/returns", input, JsonOptions)));
			try
			{
				foreach (var response in responses) response.StatusCode.ShouldBeOneOf(HttpStatusCode.NotFound, HttpStatusCode.MethodNotAllowed);
				(await ReadAdmissionReturnSourceRowsAsync(studentId)).ShouldBe(before);
				await InTenantAsync(async services =>
				{
					(await services.GetRequiredService<IRepository<StudentRecordReturnHandoff, Guid>>().CountAsync(x => x.StudentId == studentId)).ShouldBe(0);
					return true;
				});
			}
			finally { foreach (var response in responses) response.Dispose(); }
		}
	}

	private async Task<(string Student, string Enrollment, string Detail)> ReadAdmissionReturnSourceRowsAsync(Guid studentId)
	{
		await using var connection = new NpgsqlConnection(factory.ConnectionString);
		await connection.OpenAsync();
		await using var command = new NpgsqlCommand("""
			SELECT to_jsonb(student)::text, to_jsonb(enrollment)::text, to_jsonb(detail)::text
			FROM "AppStudents" student
			JOIN "AppStudentEnrollments" enrollment ON enrollment."StudentId" = student."Id" AND enrollment."TenantId" = student."TenantId"
			JOIN "AppStudentAdditionalDetails" detail ON detail."Id" = student."Id" AND detail."TenantId" = student."TenantId"
			WHERE student."Id" = @student AND student."TenantId" = @tenant
			""", connection);
		command.Parameters.AddWithValue("student", studentId);
		command.Parameters.AddWithValue("tenant", TenantId);
		await using var reader = await command.ExecuteReaderAsync();
		(await reader.ReadAsync()).ShouldBeTrue();
		var result = (reader.GetString(0), reader.GetString(1), reader.GetString(2));
		(await reader.ReadAsync()).ShouldBeFalse();
		return result;
	}

	private Task<Guid> CreateRetiredReturnExitAdminAsync() => InTenantAsync(async services =>
	{
		var roles = services.GetRequiredService<IdentityRoleManager>();
		if (!await roles.RoleExistsAsync("admin"))
			(await roles.CreateAsync(new IdentityRole(Guid.NewGuid(), "admin", TenantId))).Succeeded.ShouldBeTrue();
		var users = services.GetRequiredService<IdentityUserManager>();
		var id = Guid.NewGuid();
		var actor = new IdentityUser(id, $"retirement-exit-{id:N}", $"retirement-exit-{id:N}@example.test", TenantId);
		(await users.CreateAsync(actor)).Succeeded.ShouldBeTrue();
		(await users.AddToRoleAsync(actor, "admin")).Succeeded.ShouldBeTrue();
		await services.GetRequiredService<IRepository<UserScopeAssignment, Guid>>().InsertAsync(new(Guid.NewGuid(), TenantId, userId: id, description: "Retired return route test"), true);
		return id;
	});

	private Task<AdmissionOffering> SeedAdmissionReturnConcurrencyOfferingAsync(Fixture fixture, AdmissionEntryMode mode, bool includeFinalDecision = false) =>
		SeedAdmissionReturnConcurrencyOfferingAsync(fixture.SourceYear, mode, includeFinalDecision);

	private async Task<AdmissionOffering> SeedAdmissionReturnConcurrencyOfferingAsync(Guid academicYearId, AdmissionEntryMode mode, bool includeFinalDecision = false) => await InTenantAsync(async services =>
	{
		var today = AdmissionCycleWindowEvaluator.GetInstitutionDate(DateTime.UtcNow);
		var fixtureKey = Guid.NewGuid().ToString("N")[..12];
		var returnCode = "PG_RETURN_" + fixtureKey;
		var cycle = new AdmissionCycle(Guid.NewGuid(), TenantId, "Provider return " + mode, returnCode, academicYearId, today.AddDays(-5), today.AddDays(30));
		cycle.Publish(Guid.Parse(ShikshaMitra.Infrastructure.Auth.TestAuthHandler.TestUserId), DateTime.UtcNow);
		await services.GetRequiredService<IRepository<AdmissionCycle, Guid>>().InsertAsync(cycle, true);
		var forms = services.GetRequiredService<IRepository<AdmissionFormDefinition, Guid>>();
		var inquiryForm = new AdmissionFormDefinition(Guid.NewGuid(), TenantId, "Return inquiry " + mode, "RETURN_INQUIRY_" + fixtureKey, AdmissionFormLayoutType.SinglePage, purpose: AdmissionFormPurpose.Inquiry);
		var registrationForm = new AdmissionFormDefinition(Guid.NewGuid(), TenantId, "Return registration " + mode, "RETURN_REG_" + fixtureKey, AdmissionFormLayoutType.SinglePage);
		foreach (var form in new[] { inquiryForm, registrationForm })
		{
			form.Publish(null);
			await forms.InsertAsync(form, true);
			var section = new AdmissionFormSectionDefinition(Guid.NewGuid(), form.Id, "DETAILS", "Details", 0, null);
			await services.GetRequiredService<IRepository<AdmissionFormSectionDefinition, Guid>>().InsertAsync(section, true);
			await services.GetRequiredService<IRepository<AdmissionFormFieldDefinition, Guid>>().InsertAsync(new(Guid.NewGuid(), form.Id, section.Id,
				"NOTES", "Additional notes", AdmissionFormFieldType.Text, AdmissionFormBindingType.Custom, null, false, false, 0, null, null, null, null, null), true);
		}
		var workflow = new AdmissionWorkflowDefinition(Guid.NewGuid(), TenantId, "Provider return " + mode, returnCode);
		workflow.Publish(null);
		await services.GetRequiredService<IRepository<AdmissionWorkflowDefinition, Guid>>().InsertAsync(workflow, true);
		var formStage = new AdmissionWorkflowStageDefinition(Guid.NewGuid(), workflow.Id, "FORM", "Registration", AdmissionWorkflowStageType.Form, 0, true, false, null,
			JsonSerializer.Serialize(new { formDefinitionId = registrationForm.Id }), isEntryStage: true);
		var done = new AdmissionWorkflowStageDefinition(Guid.NewGuid(), workflow.Id, "DONE", "Ready for review",
			includeFinalDecision ? AdmissionWorkflowStageType.Approval : AdmissionWorkflowStageType.Custom, 1, true, false, null, null, isTerminalStage: true);
		var stages = services.GetRequiredService<IRepository<AdmissionWorkflowStageDefinition, Guid>>();
		await stages.InsertAsync(formStage, true); await stages.InsertAsync(done, true);
		await services.GetRequiredService<IRepository<AdmissionWorkflowTransitionDefinition, Guid>>().InsertAsync(new(Guid.NewGuid(), workflow.Id, formStage.Id, done.Id, 1, isDefault: true), true);
		var offering = new AdmissionOffering(Guid.NewGuid(), TenantId, cycle.Id, null, factory.SeededBoardId, factory.SeededMediumId,
			factory.SeededMediumStageId, factory.SeededStandardId, returnCode, true, null, null, track: mode == AdmissionEntryMode.DirectRegistration ? AdmissionTrack.Staff : AdmissionTrack.General, entryMode: mode);
		offering.ConfigureReferences(workflow.Id, mode == AdmissionEntryMode.Inquiry ? inquiryForm.Id : null, registrationForm.Id);
		await services.GetRequiredService<IRepository<AdmissionOffering, Guid>>().InsertAsync(offering, true);
		return offering;
	});
}
