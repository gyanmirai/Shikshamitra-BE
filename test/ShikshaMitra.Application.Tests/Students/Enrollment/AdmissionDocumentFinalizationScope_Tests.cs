using System;
using System.Security.Claims;
using System.Threading.Tasks;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Students.StudentEnrollments.Onboarding;
using ShikshaMitra.Students.StudentRecords;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Security.Claims;
using Xunit;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public partial class AdmissionWorkflowRuntimeIntegration_Tests
{
	[Fact]
	public Task Duplicate_identity_with_school_mask_blocks_creation_without_exposing_match() => RunCertificationScenarioAsync(async () =>
	{
		var fixture = await CreateCertificationFixtureAsync("MaskedDuplicate");
		var existing = await CreateExistingStudentAsync(fixture.Offering, fixture.Applicant.FirstName, fixture.Applicant.LastName!);
		var policy = StudentRecordsPolicy.Starter();
		policy.Access.Masks.Add(new() { FieldGroup = "Identity", AllowedRoleNames = [] });
		await PublishDirectoryPolicyAsync(policy);
		var preview = await _applicationAppService.GetFinalizationPreviewAsync(fixture.Application.Id);
		preview.PossibleMatches.ShouldBeEmpty(); preview.IsReady.ShouldBeFalse();
		System.Text.Json.JsonSerializer.Serialize(preview).ShouldNotContain(existing.Id.ToString());
		(await Should.ThrowAsync<BusinessException>(() => FinalizeAsync(fixture.Application, true, "masked-duplicate")))
			.Code.ShouldBe(StudentOnboardingErrorCodes.DuplicateResolutionRequired);
	});
	[Fact]
	public Task Duplicate_identity_outside_scope_blocks_new_student_without_disclosing_details() => RunCertificationScenarioAsync(async () =>
	{
		var fixture = await CreateCertificationFixtureAsync("RestrictedDuplicate");
		var year = (await WithUnitOfWorkAsync(() => _cycleRepository.GetAsync(fixture.Offering.AdmissionCycleId))).AcademicYearId;
		var hiddenId = await WithUnitOfWorkAsync(async () =>
		{
			var other = await _standardManager.CreateAsync(fixture.Offering.StageId, $"Hidden {Guid.NewGuid():N}"[..26], 11, null);
			await _standardRepository.InsertAsync(other, true);
			var student = Student.CreateDirectRegistration(Guid.NewGuid(), TestTenantId, fixture.Applicant.FirstName, null, fixture.Applicant.LastName,
				year, fixture.Offering.BoardId, fixture.Offering.MediumId, fixture.Offering.StageId, other.Id, null,
				new DateTimeOffset(CertificationBirthDate, TimeSpan.Zero), GenderEnum.Male, "9000000001");
			student.AssignGrNumber("PRIVATE-GR-9876");
			await _studentRepository.InsertAsync(student, true);
			return student.Id;
		});
		var staffId = Guid.NewGuid();
		await EnsureTestIdentityUserAsync(staffId, $"duplicate-staff-{staffId:N}");
		await _scopeRepository.InsertAsync(new UserScopeAssignment(Guid.NewGuid(), TestTenantId, userId: staffId,
			academicYearId: year, educationBoardId: fixture.Offering.BoardId, educationMediumId: fixture.Offering.MediumId,
			educationMediumStageId: fixture.Offering.StageId, standardId: fixture.Offering.StandardId), autoSave: true);
		using var staff = _principalAccessor.Change(new ClaimsPrincipal(new ClaimsIdentity(
			[new Claim(AbpClaimTypes.UserId, staffId.ToString()), new Claim(AbpClaimTypes.UserName, "duplicate-staff")], "Test")));
		var preview = await _applicationAppService.GetFinalizationPreviewAsync(fixture.Application.Id);
		preview.PossibleMatches.ShouldBeEmpty();
		preview.IsReady.ShouldBeFalse();
		var serialized = System.Text.Json.JsonSerializer.Serialize(preview);
		serialized.ShouldNotContain(hiddenId.ToString()); serialized.ShouldNotContain("PRIVATE-GR-9876");
		(await Should.ThrowAsync<BusinessException>(() => FinalizeAsync(fixture.Application, true, "restricted-duplicate")))
			.Code.ShouldBe(StudentOnboardingErrorCodes.DuplicateResolutionRequired);
	});
	[Fact]
	public Task Document_finalization_scope_allows_assigned_standard_and_denies_another_under_the_same_board() =>
		RunCertificationScenarioAsync(async () =>
		{
			var allowed = await CreateCertificationFixtureAsync("ScopedFinalization", acceptOffer: false);
			var otherOffering = await WithUnitOfWorkAsync(async () =>
			{
				var otherStandard = await _standardManager.CreateAsync(allowed.Offering.StageId,
					$"Other grade {Guid.NewGuid():N}"[..28], 11, null);
				await _standardRepository.InsertAsync(otherStandard, autoSave: true);
				var offering = new AdmissionOffering(Guid.NewGuid(), TestTenantId, allowed.Offering.AdmissionCycleId,
					null, allowed.Offering.BoardId, allowed.Offering.MediumId, allowed.Offering.StageId,
					otherStandard.Id, "OTHER_STANDARD", true, null, null);
				offering.ConfigureReferences(allowed.Offering.WorkflowDefinitionId,
					allowed.Offering.InquiryFormDefinitionId, allowed.Offering.ApplicationFormDefinitionId);
				return await _offeringRepository.InsertAsync(offering, autoSave: true);
			});
			var applicant = await CreateCertificationApplicantAsync("OutsideScope", true, true, null);
			var denied = await StartFixtureApplicationAsync(applicant.Id, otherOffering.Id);
			var year = (await WithUnitOfWorkAsync(() => _cycleRepository.GetAsync(allowed.Offering.AdmissionCycleId))).AcademicYearId;
			var staffId = Guid.NewGuid();
			await EnsureTestIdentityUserAsync(staffId, $"admission-staff-{staffId:N}");
			await _scopeRepository.InsertAsync(new UserScopeAssignment(Guid.NewGuid(), TestTenantId, userId: staffId,
				academicYearId: year, educationBoardId: allowed.Offering.BoardId, educationMediumId: allowed.Offering.MediumId,
				educationMediumStageId: allowed.Offering.StageId, standardId: allowed.Offering.StandardId,
				description: "Access only the assigned admission standard"), autoSave: true);
			using var staff = _principalAccessor.Change(new ClaimsPrincipal(new ClaimsIdentity(
			[
				new Claim(AbpClaimTypes.UserId, staffId.ToString()),
				new Claim(AbpClaimTypes.UserName, "scoped-admission-staff")
			], "Test")));
			(await _applicationAppService.FindAsync(denied.Id)).ShouldBeNull();
			(await _applicationAppService.FindAsync(Guid.NewGuid())).ShouldBeNull();
			await Should.ThrowAsync<EntityNotFoundException>(() => _applicationAppService.GetAsync(denied.Id));
			await Should.ThrowAsync<EntityNotFoundException>(() => _applicationAppService.GetWorkflowAsync(denied.Id));
			await Should.ThrowAsync<EntityNotFoundException>(() => _applicationAppService.GetFinalizationPreviewAsync(denied.Id));
			await Should.ThrowAsync<EntityNotFoundException>(() => _applicationAppService.MarkInReviewAsync(denied.Id,
				Decision(denied, "Unauthorized decision")));
			await Should.ThrowAsync<EntityNotFoundException>(() => FinalizeAsync(denied, true, "denied-standard-finalization"));
			(await _applicationAppService.FindAsync(allowed.Application.Id)).ShouldNotBeNull();
			var accepted = await _applicationAppService.GetAsync(allowed.Application.Id);
			(await _applicationAppService.GetFinalizationPreviewAsync(accepted.Id)).IsReady.ShouldBeTrue();
			var finalized = await FinalizeAsync(accepted, true, "allowed-standard-finalization");
			finalized.Application.Status.ShouldBe(AdmissionApplicationStatus.AdmissionFinalized);
		});
}
