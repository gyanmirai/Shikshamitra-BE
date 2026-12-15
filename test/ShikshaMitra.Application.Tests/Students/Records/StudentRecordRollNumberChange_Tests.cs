using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Students.Records;
using ShikshaMitra.Students.StudentEnrollments.Onboarding;
using ShikshaMitra.Students.StudentRecords;
using ShikshaMitra.TenantSettings.Divisions;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Xunit;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public partial class AdmissionWorkflowRuntimeIntegration_Tests
{
	[Fact]
	public Task Record_roll_correction_applies_only_the_roll_and_replays_the_request() => RunCertificationScenarioAsync(async () =>
	{
		var fixture = await DivisionChangeFixtureAsync(17);
		var policy = StudentRecordsPolicy.Starter();
		policy.Changes["Placement"].Mode = "Direct";
		await PublishDirectoryPolicyAsync(policy);
		await WithUnitOfWorkAsync(async () =>
		{
			var student = await _studentRepository.GetAsync(fixture.Student.Id);
			student.AssignGrNo(1027);
			await _studentRepository.UpdateAsync(student, true);
		});
		var input = RollCorrectionInput(fixture.Student);
		var changed = await fixture.Service.CreateRollNumberChangeAsync(fixture.Student.Id, input);
		changed.Status.ShouldBe("Applied");
		changed.Action.ShouldBe("Placement");
		changed.IsRollNumberChange.ShouldBeTrue();
		changed.IsDivisionChange.ShouldBeFalse();
		changed.Before!.Value.GetProperty("rollNumber").GetInt32().ShouldBe(17);
		changed.Proposed!.Value.GetProperty("rollNumber").GetInt32().ShouldBe(21);
		(await fixture.Service.CreateRollNumberChangeAsync(fixture.Student.Id, input)).Id.ShouldBe(changed.Id);
		input.RollNumber = 22;
		(await Should.ThrowAsync<BusinessException>(() => fixture.Service.CreateRollNumberChangeAsync(fixture.Student.Id, input)))
			.Code.ShouldBe("Students:Records:IdempotencyConflict");
		input.ClientKey = Guid.NewGuid().ToString("N");
		(await Should.ThrowAsync<BusinessException>(() => fixture.Service.CreateRollNumberChangeAsync(fixture.Student.Id, input)))
			.Code.ShouldBe("Students:Records:StaleSnapshot");
		var caseId = await WithUnitOfWorkAsync(async () =>
		{
			var saved = await _studentRepository.GetAsync(fixture.Student.Id);
			var enrollment = await _studentEnrollmentRepository.GetAsync(e => e.StudentId == saved.Id && e.AcademicYearId == saved.AcademicYearId);
			saved.RollNo.ShouldBe(21);
			enrollment.RollNumber.ShouldBe(21);
			saved.GrNo.ShouldBe(1027);
			saved.AcademicYearId.ShouldBe(fixture.Student.AcademicYearId);
			saved.StandardId.ShouldBe(fixture.Student.StandardId);
			enrollment.StandardId.ShouldBe(fixture.Student.StandardId);
			saved.DivisionId.ShouldBe(fixture.Student.DivisionId);
			enrollment.DivisionId.ShouldBe(fixture.Student.DivisionId);
			var historical = await GetRequiredService<IRepository<StudentOnboardingCase, Guid>>()
				.GetAsync(c => c.StudentId == saved.Id && c.StudentEnrollmentId == enrollment.Id);
			historical.RollNumber.ShouldBe(17);
			return historical.Id;
		});
		var onboarding = GetRequiredService<IStudentOnboardingAppService>();
		var detail = await onboarding.GetAsync(caseId);
		detail.CurrentEnrollment.ShouldNotBeNull();
		detail.CurrentEnrollment.RollNumber.ShouldBe(21);
		detail.CurrentEnrollment.DivisionId.ShouldBe(input.DivisionId);
		var worklist = await onboarding.GetListAsync(new()
		{
			AcademicYearId = input.AcademicYearId, RollNumberFilter = 21, Sorting = "RollNumber asc"
		});
		worklist.Items.Single(row => row.Id == caseId).CurrentEnrollment.ShouldBe(detail.CurrentEnrollment);
	});

	[Theory]
	[InlineData(null, StudentRecordsErrorCodes.RollNumberChangeRequiresAssignedRoll)]
	[InlineData(12, "Students:Records:StaleSnapshot")]
	public Task Record_roll_correction_rejects_blank_and_outdated_enrollment_identifiers(int? current, string code) => RunCertificationScenarioAsync(async () =>
	{
		var fixture = await DivisionChangeFixtureAsync(current);
		var input = RollCorrectionInput(fixture.Student);
		if (current.HasValue) input.DivisionId = fixture.Input.DivisionId!.Value;
		(await Should.ThrowAsync<BusinessException>(() => fixture.Service.CreateRollNumberChangeAsync(fixture.Student.Id, input)))
			.Code.ShouldBe(code);
	});

	[Fact]
	public Task Record_roll_correction_obeys_the_school_assignment_mode() => RunCertificationScenarioAsync(async () =>
	{
		var fixture = await DivisionChangeFixtureAsync(17);
		var onboarding = GetRequiredService<IStudentOnboardingAppService>();
		await onboarding.SaveSettingsAsync(new()
		{
			AcademicYearId = fixture.Student.AcademicYearId,
			ConfigurationJson = """
				{
					"readinessAccess": {},
					"onboardingProfiles": [],
					"grNumber": { "assignmentMode": "manual", "configurations": [] },
					"rollNumber": { "assignmentMode": "automatic", "configurations": [] },
					"divisionChange": { "configurations": [] }
				}
				"""
		});
		(await Should.ThrowAsync<BusinessException>(() => fixture.Service.CreateRollNumberChangeAsync(fixture.Student.Id, RollCorrectionInput(fixture.Student))))
			.Code.ShouldBe(StudentRecordsErrorCodes.RollNumberChangeManualUnavailable);
	});

	[Fact]
	public Task Record_roll_correction_only_projects_the_live_enrollment_to_staff_in_its_current_division_scope() => RunCertificationScenarioAsync(async () =>
	{
		var fixture = await DivisionChangeFixtureAsync(17);
		var policy = StudentRecordsPolicy.Starter();
		policy.Changes["Placement"].Mode = "Direct";
		await PublishDirectoryPolicyAsync(policy);
		(await fixture.Service.CreateDivisionChangeAsync(fixture.Student.Id, fixture.Input)).Status.ShouldBe("Applied");
		var input = RollCorrectionInput(fixture.Student);
		input.DivisionId = fixture.Input.DivisionId!.Value;
		(await fixture.Service.CreateRollNumberChangeAsync(fixture.Student.Id, input)).Status.ShouldBe("Applied");
		var readerId = Guid.NewGuid();
		await EnsureTestIdentityUserAsync(readerId, $"historical-record-reader-{readerId:N}");
		var caseId = await WithUnitOfWorkAsync(async () =>
		{
			await _scopeRepository.InsertAsync(new UserScopeAssignment(Guid.NewGuid(), TestTenantId, userId: readerId,
				academicYearId: fixture.Student.AcademicYearId, educationBoardId: fixture.Offering.BoardId, educationMediumId: fixture.Offering.MediumId,
				educationMediumStageId: fixture.Offering.StageId, standardId: fixture.Student.StandardId, divisionId: fixture.Student.DivisionId), true);
			var historical = await GetRequiredService<IRepository<StudentOnboardingCase, Guid>>()
				.GetAsync(c => c.StudentId == fixture.Student.Id && c.StudentEnrollmentId.HasValue);
			return historical.Id;
		});
		var onboarding = GetRequiredService<IStudentOnboardingAppService>();
		(await onboarding.GetAsync(caseId)).CurrentEnrollment!.DivisionId.ShouldBe(input.DivisionId);
		async Task<bool> ContainsCaseAsync(StudentOnboardingListInput filters)
		{
			filters.StandardId = input.StandardId;
			filters.AcademicYearId = input.AcademicYearId;
			return (await onboarding.GetListAsync(filters)).Items.Any(row => row.Id == caseId);
		}
		(await ContainsCaseAsync(new() { DivisionId = fixture.Student.DivisionId })).ShouldBeTrue();
		(await ContainsCaseAsync(new() { DivisionId = input.DivisionId })).ShouldBeFalse();
		(await ContainsCaseAsync(new() { UseCurrentPlacement = true, DivisionId = input.DivisionId })).ShouldBeTrue();
		(await ContainsCaseAsync(new() { UseCurrentPlacement = true, DivisionId = fixture.Student.DivisionId })).ShouldBeFalse();
		(await ContainsCaseAsync(new() { UseCurrentPlacement = true, DivisionIds = [input.DivisionId], IncludeUnassignedDivisions = true })).ShouldBeTrue();
		(await ContainsCaseAsync(new() { UseCurrentPlacement = true, DivisionId = fixture.Student.DivisionId, IncludeUnassignedDivisions = true })).ShouldBeFalse();
		(await ContainsCaseAsync(new() { UseCurrentPlacement = true, UnassignedDivisionOnly = true })).ShouldBeFalse();
		(await ContainsCaseAsync(new() { UseCurrentPlacement = true, PlacementDivisionId = input.DivisionId, Sorting = "Placement asc" })).ShouldBeTrue();
		(await ContainsCaseAsync(new() { UseCurrentPlacement = true, PlacementDivisionId = fixture.Student.DivisionId, Sorting = "DivisionName desc" })).ShouldBeFalse();
		using (_principalAccessor.Change(ProfilePrincipal(readerId)))
		{
			var detail = await onboarding.GetAsync(caseId);
			detail.RollNumber.ShouldBe(17);
			detail.CurrentEnrollment.ShouldBeNull();
			var historicalRows = await onboarding.GetListAsync(new() { AcademicYearId = input.AcademicYearId, RollNumberFilter = 17 });
			historicalRows.Items.Single(row => row.Id == caseId).CurrentEnrollment.ShouldBeNull();
			var liveRows = await onboarding.GetListAsync(new() { AcademicYearId = input.AcademicYearId, RollNumberFilter = 21 });
			liveRows.Items.ShouldNotContain(row => row.Id == caseId);
			(await ContainsCaseAsync(new() { UseCurrentPlacement = true, DivisionId = fixture.Student.DivisionId })).ShouldBeTrue();
			(await ContainsCaseAsync(new() { UseCurrentPlacement = true, DivisionId = input.DivisionId })).ShouldBeFalse();
		}
	});

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public Task Record_roll_correction_rejects_an_active_or_pending_roll_for_another_student(bool pending) => RunCertificationScenarioAsync(async () =>
	{
		var fixture = await DivisionChangeFixtureAsync(17);
		var other = await CreateExistingStudentAsync(fixture.Offering, "CompetingRoll", "Student");
		other = await WithUnitOfWorkAsync(async () =>
		{
			var student = await _studentRepository.GetAsync(other.Id);
			student.UpdateAcademicPlacement(fixture.Student.AcademicYearId!.Value, fixture.Offering.BoardId, fixture.Offering.MediumId,
				fixture.Offering.StageId, fixture.Student.StandardId!.Value, fixture.Student.DivisionId);
			student.AssignRollNo(pending ? 18 : 21);
			await _studentRepository.UpdateAsync(student, true);
			return student;
		});
		await GrantCompletedRecordAsync(other, other.RollNo);
		if (pending)
		{
			var policy = StudentRecordsPolicy.Starter();
			policy.Changes["Placement"].Stages = [new() { RoleNames = ["RollReviewer"] }];
			await PublishDirectoryPolicyAsync(policy);
			(await fixture.Service.CreateRollNumberChangeAsync(other.Id, RollCorrectionInput(other))).Status.ShouldBe("Pending");
		}
		(await Should.ThrowAsync<BusinessException>(() => fixture.Service.CreateRollNumberChangeAsync(fixture.Student.Id, RollCorrectionInput(fixture.Student))))
			.Code.ShouldBe(StudentOnboardingErrorCodes.RollNumberDuplicate);
	});

	[Theory]
	[InlineData("student")]
	[InlineData("division")]
	[InlineData("case")]
	public Task Record_roll_correction_rechecks_identifier_locks_after_approval(string lockOwner) => RunCertificationScenarioAsync(async () =>
	{
		const string roleName = "RollCorrectionReviewer";
		var fixture = await DivisionChangeFixtureAsync(17);
		var policy = StudentRecordsPolicy.Starter();
		policy.Changes["Placement"].Stages = [new() { RoleNames = [roleName] }];
		await PublishDirectoryPolicyAsync(policy);
		var input = RollCorrectionInput(fixture.Student);
		var pending = await fixture.Service.CreateRollNumberChangeAsync(fixture.Student.Id, input);
		pending.Status.ShouldBe("Pending");
		var decision = new StudentRecordDecisionDto { ConcurrencyStamp = pending.ConcurrencyStamp, Reason = "Roll reviewed" };
		(await Should.ThrowAsync<BusinessException>(() => fixture.Service.ApproveAsync(pending.Id, decision)))
			.Code.ShouldBe("Students:Records:ApproverRequired");
		input.ClientKey = Guid.NewGuid().ToString("N");
		(await Should.ThrowAsync<BusinessException>(() => fixture.Service.CreateRollNumberChangeAsync(fixture.Student.Id, input)))
			.Code.ShouldBe(StudentRecordsErrorCodes.RollNumberChangePending);
		var reviewer = Guid.NewGuid();
		await EnsureTestIdentityUserAsync(reviewer, $"roll-review-{reviewer:N}");
		await WithUnitOfWorkAsync(async () =>
		{
			await _scopeRepository.InsertAsync(new UserScopeAssignment(Guid.NewGuid(), TestTenantId, userId: reviewer), true);
			var roles = GetRequiredService<IdentityRoleManager>();
			(await roles.CreateAsync(new IdentityRole(Guid.NewGuid(), roleName, TestTenantId))).Succeeded.ShouldBeTrue();
			var users = GetRequiredService<IdentityUserManager>();
			(await users.AddToRoleAsync((await users.FindByIdAsync(reviewer.ToString()))!, roleName)).Succeeded.ShouldBeTrue();
			if (lockOwner == "division")
			{
				var divisions = GetRequiredService<IRepository<Division, Guid>>();
				var division = await divisions.GetAsync(input.DivisionId);
				division.ExtraProperties[$"IdentifierGroupLocked:{input.AcademicYearId:N}:roll"] = true;
				await divisions.UpdateAsync(division, true);
			}
			else if (lockOwner == "case")
			{
				var cases = GetRequiredService<IRepository<StudentOnboardingCase, Guid>>();
				var linked = await cases.GetAsync(c => c.StudentId == fixture.Student.Id && c.StudentEnrollmentId.HasValue);
				linked.SetIdentifierLocked("roll", true);
				await cases.UpdateAsync(linked, true);
			}
			else
			{
				var student = await _studentRepository.GetAsync(fixture.Student.Id);
				student.SetIdentifierLocked("roll", true);
				await _studentRepository.UpdateAsync(student, true);
			}
		});
		(await Should.ThrowAsync<BusinessException>(() => fixture.Service.CreateRollNumberChangeAsync(fixture.Student.Id, input)))
			.Code.ShouldBe("Students:Onboarding:IdentifierLocked");
		using (_principalAccessor.Change(ProfilePrincipal(reviewer)))
		{
			var reviewed = await fixture.Service.ApproveAsync(pending.Id, decision);
			reviewed.Status.ShouldBe("Conflict");
			reviewed.ExceptionCode.ShouldBe("Students:Onboarding:IdentifierLocked");
			reviewed.Decisions.ShouldHaveSingleItem().ActorId.ShouldBe(reviewer);
		}
		(await fixture.Service.GetDivisionChangeOptionsAsync(fixture.Student.Id)).RollNumber.ShouldBe(17);
	});

	private static CreateStudentRollNumberChangeDto RollCorrectionInput(Student student) => new()
	{
		AcademicYearId = student.AcademicYearId!.Value, StandardId = student.StandardId!.Value, DivisionId = student.DivisionId!.Value,
		ExpectedRollNumber = student.RollNo, RollNumber = 21, Reason = "Correct the assigned classroom roll", ClientKey = Guid.NewGuid().ToString("N")
	};
}
