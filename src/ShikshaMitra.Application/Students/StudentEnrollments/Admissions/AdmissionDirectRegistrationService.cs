using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

[RemoteService(false)]
public class AdmissionDirectRegistrationService
	: ApplicationService, ITransientDependency
{
	private readonly IRepository<AdmissionApplicant, Guid> applicantRepository;
	private readonly IRepository<AdmissionFamily, Guid> familyRepository;
	private readonly IRepository<AdmissionGuardian, Guid> guardianRepository;
	private readonly IRepository<AdmissionOffering, Guid> offeringRepository;
	private readonly IRepository<AdmissionApplication, Guid> applicationRepository;
	private readonly IRepository<AdmissionActivity, Guid> activityRepository;
	private readonly IAdmissionReferenceSequenceRepository referenceSequenceRepository;
	private readonly AdmissionOfferingRuntimeService offeringRuntime;
	private readonly AdmissionApplicationScopeAccessService applicationScope;
	private readonly AdmissionDirectFamilyMatchService familyMatchService;
	private readonly AdmissionApplicationLifecycleService lifecycleService;

	public AdmissionDirectRegistrationService(
		IRepository<AdmissionApplicant, Guid> applicantRepository,
		IRepository<AdmissionFamily, Guid> familyRepository,
		IRepository<AdmissionGuardian, Guid> guardianRepository,
		IRepository<AdmissionOffering, Guid> offeringRepository,
		IRepository<AdmissionApplication, Guid> applicationRepository,
		IRepository<AdmissionActivity, Guid> activityRepository,
		IAdmissionReferenceSequenceRepository referenceSequenceRepository,
		AdmissionOfferingRuntimeService offeringRuntime,
		AdmissionApplicationScopeAccessService applicationScope,
		AdmissionDirectFamilyMatchService familyMatchService,
		AdmissionInquiryPeopleService peopleService,
		AdmissionIntakeAssignmentService intakeAssignmentService,
		AdmissionApplicationLifecycleService lifecycleService
	)
	{
		this.applicantRepository = applicantRepository;
		this.familyRepository = familyRepository;
		this.guardianRepository = guardianRepository;
		this.offeringRepository = offeringRepository;
		this.applicationRepository = applicationRepository;
		this.activityRepository = activityRepository;
		this.referenceSequenceRepository = referenceSequenceRepository;
		this.offeringRuntime = offeringRuntime;
		this.applicationScope = applicationScope;
		this.familyMatchService = familyMatchService;
		_ = peopleService;
		_ = intakeAssignmentService;
		this.lifecycleService = lifecycleService;
	}

	public Task<AdmissionApplicationDto> StartAsync(StartAdmissionDirectRegistrationDto input) =>
		StartCoreAsync(input, null);

	public Task<List<AdmissionDirectFamilyMatchDto>> FindFamiliesAsync(Guid offeringId, string guardianMobile, string? guardianEmail = null) =>
		familyMatchService.FindForSpecialRegistrationAsync(offeringId, guardianMobile, guardianEmail);

	public async Task<AdmissionDirectRegistrationReviewDto> ReviewAsync(AdmissionDirectRegistrationReviewInput input)
	{
		var offering = (await offeringRuntime.GetAvailableAsync(input.AdmissionOfferingId)).Offering;
		AdmissionDirectRegistrationEntryPolicy.EnsureAllowed(offering);
		if (string.IsNullOrWhiteSpace(input.ApplicantName) || !input.ApplicantDateOfBirth.HasValue || input.ApplicantDateOfBirth.Value.Date > Clock.Now.Date)
			throw new BusinessException(AdmissionErrorCodes.InquiryIdentityIncomplete);
		AdmissionCoreFieldPolicy.EnsureParentEmail(input.GuardianEmail);
		var phone = AdmissionInquiryPhoneValidator.NormalizeAndValidateIndianMobile(input.GuardianMobile);
		var (families, visible) = await familyMatchService.FindScopedFamilyLinkMatchesAsync(phone, input.GuardianEmail);
		var familyIds = families.Select(family => family.FamilyId).ToArray();
		var byFamily = families.ToDictionary(family => family.FamilyId);
		return new AdmissionDirectRegistrationReviewDto
		{
			PossibleDuplicate = await HasDuplicateAsync(offering.AdmissionCycleId, input.ApplicantName, input.ApplicantDateOfBirth.Value, phone, input.GuardianEmail, familyIds, scoped: true),
			Matches = visible.Select(child =>
			{
				var family = byFamily[child.FamilyId];
				return new AdmissionInquiryDuplicateMatchDto
				{
					ApplicantId = child.Id, FamilyId = child.FamilyId, ApplicantName = FullName(child.FirstName, child.MiddleName, child.LastName),
					DateOfBirth = child.DateOfBirth, CanLinkFamily = true, Parents = family.Parents,
					MatchByMobile = family.MatchByMobile, MatchByEmail = family.MatchByEmail
				};
			}).OrderBy(child => child.ApplicantName).ThenBy(child => child.ApplicantId).ToList()
		};
	}

	private async Task<bool> HasDuplicateAsync(Guid cycleId, string name, DateTime birthDate, string phone, string? email,
		Guid[] familyIds, bool scoped)
	{
		var applications = scoped ? await applicationScope.GetScopedApplicationsAsync() : await applicationRepository.GetQueryableAsync();
		var inquiries = scoped
			? await LazyServiceProvider.LazyGetRequiredService<AdmissionInquiryScopeAccessService>().GetScopedQueryAsync()
			: await LazyServiceProvider.LazyGetRequiredService<IRepository<AdmissionInquiry, Guid>>().GetQueryableAsync();
		if (scoped && !await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Students.AdmissionApplications.View)) applications = applications.Where(_ => false);
		if (scoped && !await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Students.AdmissionInquiries.View)) inquiries = inquiries.Where(_ => false);
		var candidates = (await applicantRepository.GetQueryableAsync()).Where(child => child.TenantId == CurrentTenant.Id);
		if (scoped) candidates = await LazyServiceProvider.LazyGetRequiredService<AdmissionSiblingSourceVisibilityService>().ApplyAsync(candidates);
		var day = birthDate.Date;
		var normalizedEmail = AdmissionSiblingParentSelection.NormalizeEmail(email);
		var matches = await AsyncExecuter.ToListAsync(candidates.Where(child =>
			(child.DateOfBirth == day || child.DateOfBirth == null &&
				(Enumerable.Contains(familyIds, child.FamilyId) || inquiries.Any(inquiry => inquiry.ApplicantId == child.Id && inquiry.AdmissionCycleId == cycleId &&
					(inquiry.NormalizedPhone == phone || normalizedEmail != null && inquiry.Email != null && inquiry.Email.ToLower() == normalizedEmail)))) &&
			(applications.Any(application => application.ApplicantId == child.Id && application.AdmissionCycleId == cycleId) ||
			 inquiries.Any(inquiry => inquiry.ApplicantId == child.Id && inquiry.AdmissionCycleId == cycleId)))
			.Select(child => new { child.FirstName, child.MiddleName, child.LastName, child.DateOfBirth }));
		return matches.Any(child => AdmissionInquiryStudentDuplicateGuard.IsSameIdentity(name, day,
			FullName(child.FirstName, child.MiddleName, child.LastName), child.DateOfBirth));
	}

	private static string FullName(params string?[] parts) => string.Join(" ", parts.Where(part => !string.IsNullOrWhiteSpace(part)).Select(part => part!.Trim()));

	internal Task<AdmissionApplicationDto> StartForReturnAsync(StartAdmissionDirectRegistrationDto input, Student student)
		=> StartCoreAsync(input, student);

	private async Task<AdmissionApplicationDto> StartCoreAsync(StartAdmissionDirectRegistrationDto input, Student? returningStudent)
	{
		ArgumentNullException.ThrowIfNull(input);
		if (input.RequestId == Guid.Empty || input.AdmissionOfferingId == Guid.Empty)
			throw new BusinessException(AdmissionInquiryManagementErrorCodes.InvalidInput,
				"A request ID and Admission Offering are required.");

		// The client keeps RequestId stable across retries. No second family/applicant is created.
		var existingApplicant = await applicantRepository.FindAsync(input.RequestId);
		if (existingApplicant != null)
		{
			if (returningStudent == null && existingApplicant.ExistingStudentId.HasValue)
				throw new BusinessException(AdmissionErrorCodes.DirectRegistrationIdempotencyConflict);
			if (returningStudent != null && existingApplicant.ExistingStudentId != returningStudent.Id)
				throw new BusinessException(AdmissionErrorCodes.DirectRegistrationIdempotencyConflict);
			return await ResolveReplayAsync(existingApplicant, input, returningStudent == null);
		}

		var offering = (await offeringRuntime.GetAvailableAsync(input.AdmissionOfferingId)).Offering;
		if (returningStudent == null)
			AdmissionDirectRegistrationEntryPolicy.EnsureAllowed(offering);
		if (offering.EntryMode is not (AdmissionEntryMode.DirectRegistration or AdmissionEntryMode.Both))
			throw new BusinessException(AdmissionErrorCodes.DirectRegistrationEntryNotAllowed,
				"Choose a direct Registration Offering. This Offering starts with Inquiry.");
		if (returningStudent == null)
			AdmissionCoreFieldPolicy.EnsureParentEmail(input.GuardianEmail);
		else if (offering.ApplicationFormDefinitionId is Guid formId)
		{
			var registrationForm = await LazyServiceProvider.LazyGetRequiredService<IRepository<AdmissionFormDefinition, Guid>>().FindAsync(formId);
			AdmissionCoreFieldPolicy.EnsureParentEmail(registrationForm == null ? null : AdmissionFormMetadataStore.ReadExperience(registrationForm).CoreFieldPolicyVersion, input.GuardianEmail);
		}
		Guid? selectedCounsellorId = null;
		if (string.IsNullOrWhiteSpace(input.ApplicantFirstName) || !input.ApplicantDateOfBirth.HasValue ||
			input.ApplicantDateOfBirth.Value.Date > Clock.Now.Date ||
			!Enum.TryParse<GenderEnum>(input.ApplicantGender, true, out var gender) || !Enum.IsDefined(gender) ||
			string.IsNullOrWhiteSpace(input.GuardianFirstName) ||
			!Enum.IsDefined(input.GuardianRelationship))
			throw new BusinessException(AdmissionErrorCodes.InquiryIdentityIncomplete,
				"Applicant and primary guardian identity is incomplete.");
		var phone = AdmissionInquiryPhoneValidator.NormalizeAndValidateIndianMobile(input.GuardianMobile);
		if (returningStudent == null)
		{
			var intakeLock = LazyServiceProvider.LazyGetRequiredService<IAdmissionPublicInquirySubmissionLock>();
			await intakeLock.AcquireDirectRegistrationAsync(CurrentTenant.Id, offering.AdmissionCycleId, input.RequestId);
			await intakeLock.AcquireIdentityAsync(CurrentTenant.Id, offering.AdmissionCycleId,
				FullName(input.ApplicantFirstName, input.ApplicantMiddleName, input.ApplicantLastName), phone, input.GuardianEmail, input.ExistingFamilyId);
			existingApplicant = await applicantRepository.FindAsync(input.RequestId);
			if (existingApplicant != null)
			{
				if (existingApplicant.ExistingStudentId.HasValue) throw new BusinessException(AdmissionErrorCodes.DirectRegistrationIdempotencyConflict);
				return await ResolveReplayAsync(existingApplicant, input, true);
			}
			if (input.CreateSeparateFamily)
				throw new BusinessException(AdmissionApplicantErrorCodes.DuplicateFamily, "Confirm the matching family or enter different parent contact details.");
		}
		if (input.FamilyLinkOnly && (returningStudent != null || !input.ExistingFamilyId.HasValue || !input.ExistingParentApplicantId.HasValue || input.ParentRelationship == null))
			throw new BusinessException(AdmissionInquiryManagementErrorCodes.InvalidInput, "Confirm an existing family and keep this child's parent relationship.");
		if (input.ParentRelationship != null && (!AdmissionSiblingParentSelection.IsRelationship(input.ParentRelationship) || input.GuardianRelationship != AdmissionGuardianRelationship.Parent) ||
			input.ExistingParentApplicantId.HasValue && (!input.ExistingFamilyId.HasValue || input.ParentRelationship == null) ||
			input.ExistingFamilyId.HasValue && input.ParentRelationship != null && !input.ExistingParentApplicantId.HasValue)
			throw new BusinessException(AdmissionInquiryManagementErrorCodes.InvalidInput, "Choose an existing family and Father or Mother.");
		if (input.ExistingFamilyId.HasValue && input.CreateSeparateFamily)
			throw new BusinessException(AdmissionInquiryManagementErrorCodes.InvalidInput,
				"Choose an existing family or create a separate family, not both.");

		var family = input.ExistingFamilyId.HasValue
			? await familyRepository.FindAsync(input.ExistingFamilyId.Value)
			: null;
		if (input.ExistingFamilyId.HasValue && family is not { Status: AdmissionFamilyStatus.Active })
			throw new BusinessException(AdmissionApplicantErrorCodes.ApplicantFamilyNotFound);
		var guardian = family?.PrimaryGuardianId.HasValue == true
			? await guardianRepository.FindAsync(family.PrimaryGuardianId.Value)
			: null;
		AdmissionSiblingParentCandidateDto? selectedParent = null;
		if (family != null && input.FamilyLinkOnly)
		{
			if (!CurrentUser.Id.HasValue) throw new BusinessException(AdmissionErrorCodes.DirectRegistrationFamilyMismatch);
			await familyMatchService.ResolveFamilyLinkAsync(family.Id, input.ExistingParentApplicantId!.Value, phone, input.GuardianEmail, [], AdmissionErrorCodes.DirectRegistrationFamilyMismatch);
			await LazyServiceProvider.LazyGetRequiredService<AdmissionInquiryFamilyConfirmationService>().ReadSourceAsync(input.ExistingParentApplicantId.Value, family.Id);
			var (matches, visible) = await familyMatchService.FindScopedFamilyLinkMatchesAsync(phone, input.GuardianEmail);
			if (!matches.Any(match => match.FamilyId == family.Id) || !visible.Any(child => child.Id == input.ExistingParentApplicantId.Value))
				throw new BusinessException(AdmissionErrorCodes.DirectRegistrationFamilyMismatch, "The selected family no longer matches. Check the parent contacts again.");
		}
		else if (family != null && input.ExistingParentApplicantId.HasValue)
		{
			if (!CurrentUser.Id.HasValue) throw new BusinessException(AdmissionErrorCodes.DirectRegistrationFamilyMismatch);
			selectedParent = await familyMatchService.ResolveParentAsync(family.Id, input.ExistingParentApplicantId.Value,
				input.ParentRelationship, phone, input.GuardianEmail, AdmissionErrorCodes.DirectRegistrationFamilyMismatch,
				rejectOtherFamilyEmailForMissingParent: returningStudent == null);
		}
		if (family != null && !input.FamilyLinkOnly && selectedParent == null && (guardian == null || guardian.FamilyId != family.Id || guardian.Mobile != phone))
			throw new BusinessException(AdmissionErrorCodes.DirectRegistrationFamilyMismatch,
				"The selected family's primary guardian does not match this mobile number.");
		if (family != null && !input.FamilyLinkOnly && selectedParent == null)
			await familyMatchService.EnsureCanLinkAsync(family.Id, phone);

		if (returningStudent == null && await HasDuplicateAsync(offering.AdmissionCycleId, FullName(input.ApplicantFirstName, input.ApplicantMiddleName, input.ApplicantLastName),
			input.ApplicantDateOfBirth!.Value, phone, input.GuardianEmail, family == null ? [] : [family.Id], scoped: false))
			throw new BusinessException(AdmissionErrorCodes.DirectRegistrationDuplicateStudent, "An admission record for this student already exists in this admission period. Review the student details before continuing.");

		if (family == null)
		{
			var accessibleMatches = await familyMatchService.FindAsync(offering.Id, phone, input.ParentRelationship == null ? null : input.GuardianEmail);
			if (accessibleMatches.Count > 0 && !input.CreateSeparateFamily)
				throw new BusinessException(AdmissionApplicantErrorCodes.DuplicateFamily,
					"A family with this guardian mobile already exists. Link that family or explicitly create a separate family.");
			if (input.CreateSeparateFamily && string.IsNullOrWhiteSpace(input.SeparateFamilyReason))
				throw new BusinessException(AdmissionApplicantErrorCodes.DuplicateFamily,
					"Record a reason before creating a separate family with the same guardian mobile.");
			var year = Clock.Now.ToUniversalTime().Year;
			var number = AdmissionReferenceNumber.Format(AdmissionReferenceKind.Family, year,
				await referenceSequenceRepository.IncrementAndGetAsync(year, AdmissionReferenceKind.Family));
			family = new AdmissionFamily(GuidGenerator.Create(), CurrentTenant.Id, number);
			guardian = new AdmissionGuardian(GuidGenerator.Create(), CurrentTenant.Id, family.Id,
				input.GuardianFirstName, input.GuardianLastName, phone, input.GuardianEmail,
				input.GuardianRelationship, isPrimaryContact: true);
			family.SetPrimaryGuardian(guardian.Id);
			await familyRepository.InsertAsync(family, autoSave: false);
			await guardianRepository.InsertAsync(guardian, autoSave: false);
		}

		var applicant = new AdmissionApplicant(input.RequestId, CurrentTenant.Id, family.Id,
			input.ApplicantFirstName, input.ApplicantMiddleName, input.ApplicantLastName,
			input.ApplicantDateOfBirth, gender.ToString(), existingStudentId: returningStudent?.Id,
			reservedStudentId: GuidGenerator.Create());
		if (input.FamilyLinkOnly)
		{
			AdmissionSiblingFamilyLink.CaptureContact(applicant, input.GuardianFirstName, input.GuardianLastName, phone, input.GuardianEmail);
			AdmissionSiblingFamilyLink.Capture(applicant, input.ExistingParentApplicantId!.Value, CurrentUser.Id!.Value, Clock.Now.ToUniversalTime());
		}
		if (selectedParent != null)
			AdmissionSiblingParentSelection.Confirm(applicant, selectedParent, CurrentUser.Id!.Value, Clock.Now.ToUniversalTime(), phone, input.GuardianEmail,
				keepSubmittedEmailForApplication: returningStudent == null);
		else if (input.ParentRelationship != null)
			AdmissionSiblingParentSelection.CaptureParent(applicant, input.ParentRelationship,
				string.Join(" ", new[] { input.GuardianFirstName, input.GuardianLastName }.Where(value => !string.IsNullOrWhiteSpace(value))), phone, input.GuardianEmail);
		else if (returningStudent == null && input.GuardianRelationship != AdmissionGuardianRelationship.Parent)
			AdmissionPrimaryContactSelection.Capture(applicant, "guardian",
				string.Join(" ", new[] { input.GuardianFirstName, input.GuardianLastName }.Where(value => !string.IsNullOrWhiteSpace(value))), phone, input.GuardianEmail,
				input.GuardianResponsibilityConfirmed, CurrentUser.Id, Clock.Now, false);
		AdmissionFamilyContactCapture.Capture(applicant, input.FamilyContacts, input.ParentRelationship);
		AdmissionPrimaryContactSelection.CaptureMainGuardian(applicant, input.FamilyContacts, input.GuardianResponsibilityConfirmed, CurrentUser.Id, Clock.Now, false);
		await applicantRepository.InsertAsync(applicant, autoSave: true);
		var application = returningStudent == null
			? await lifecycleService.StartForSpecialRegistrationAsync(applicant.Id, offering.Id)
			: await lifecycleService.StartForReturnAsync(applicant.Id, offering.Id);
		await activityRepository.InsertAsync(LazyServiceProvider.LazyGetRequiredService<StudentJourneyAuditWriter>().CreateActivity("DirectRegistrationStarted", "Registration started without an inquiry", applicant.Id, application.Id, null,
			JsonSerializer.Serialize(new
			{
				offering.Track, input.CounsellorId, AssignedCounsellorId = selectedCounsellorId,
				input.ExistingFamilyId, input.CreateSeparateFamily,
				input.SeparateFamilyReason, GuardianRelationship = input.GuardianRelationship.ToString(), input.ExistingParentApplicantId, input.ParentRelationship, input.FamilyLinkOnly
			})), autoSave: true);
		return application;
	}

	private async Task<AdmissionApplicationDto> ResolveReplayAsync(
		AdmissionApplicant applicant, StartAdmissionDirectRegistrationDto input, bool requireSpecialTrack)
	{
		var offering = await offeringRepository.FindAsync(input.AdmissionOfferingId);
		if (offering == null || offering.EntryMode is not (AdmissionEntryMode.DirectRegistration or AdmissionEntryMode.Both))
			throw new BusinessException(AdmissionErrorCodes.DirectRegistrationIdempotencyConflict);
		if (requireSpecialTrack)
			AdmissionDirectRegistrationEntryPolicy.EnsureAllowed(offering);
		var query = await applicationRepository.GetQueryableAsync();
		var application = await AsyncExecuter.FirstOrDefaultAsync(query.Where(item =>
			item.ApplicantId == applicant.Id && item.AdmissionOfferingId == input.AdmissionOfferingId &&
			!item.InquiryId.HasValue));
		if (application == null)
			throw new BusinessException(AdmissionErrorCodes.DirectRegistrationIdempotencyConflict,
				"This request ID already belongs to another registration.");
		await applicationScope.EnsureCanAccessAsync(application);
		if (!AdmissionFamilyContactCapture.MatchesRequest(applicant, input.FamilyContacts, input.ParentRelationship))
			throw new BusinessException(AdmissionErrorCodes.DirectRegistrationIdempotencyConflict,
				"This request ID already belongs to different family contact choices.");
		var family = await familyRepository.FindAsync(applicant.FamilyId);
		var guardian = family?.PrimaryGuardianId.HasValue == true
			? await guardianRepository.FindAsync(family.PrimaryGuardianId.Value) : null;
		var phone = AdmissionInquiryPhoneValidator.NormalizeAndValidateIndianMobile(input.GuardianMobile);
		var confirmation = AdmissionSiblingParentSelection.ReadConfirmation(applicant);
		var linkedSource = AdmissionSiblingFamilyLink.ReadSourceApplicantId(applicant);
		if (input.FamilyLinkOnly != linkedSource.HasValue || input.FamilyLinkOnly &&
			(linkedSource != input.ExistingParentApplicantId || input.ExistingFamilyId != applicant.FamilyId || input.CreateSeparateFamily))
			throw new BusinessException(AdmissionErrorCodes.DirectRegistrationIdempotencyConflict);
		if (input.FamilyLinkOnly)
		{
			guardian = AdmissionSiblingFamilyLink.OwnGuardian(applicant);
			if (!string.Equals(guardian?.FirstName, input.GuardianFirstName?.Trim(), StringComparison.OrdinalIgnoreCase) ||
				!string.Equals(guardian?.LastName, Normalize(input.GuardianLastName), StringComparison.OrdinalIgnoreCase) ||
				!string.Equals(guardian?.Email, AdmissionSiblingParentSelection.NormalizeEmail(input.GuardianEmail), StringComparison.OrdinalIgnoreCase))
				throw new BusinessException(AdmissionErrorCodes.DirectRegistrationIdempotencyConflict);
		}
		if (AdmissionSiblingParentSelection.IsParentFlow(applicant) && AdmissionSiblingParentSelection.ReadRelationship(applicant) != input.ParentRelationship)
			throw new BusinessException(AdmissionErrorCodes.DirectRegistrationIdempotencyConflict);
		if (!input.FamilyLinkOnly && (input.ExistingParentApplicantId.HasValue || confirmation != null))
		{
			if (confirmation == null || confirmation.SourceApplicantId != input.ExistingParentApplicantId ||
				confirmation.Relationship != input.ParentRelationship || confirmation.SubmittedMobile != phone ||
				confirmation.SubmittedEmail != AdmissionSiblingParentSelection.NormalizeEmail(input.GuardianEmail))
				throw new BusinessException(AdmissionErrorCodes.DirectRegistrationIdempotencyConflict);
		}
		if (!string.Equals(applicant.FirstName, input.ApplicantFirstName?.Trim(), StringComparison.OrdinalIgnoreCase) ||
			!string.Equals(applicant.MiddleName, Normalize(input.ApplicantMiddleName), StringComparison.OrdinalIgnoreCase) ||
			!string.Equals(applicant.LastName, Normalize(input.ApplicantLastName), StringComparison.OrdinalIgnoreCase) ||
			applicant.DateOfBirth?.Date != input.ApplicantDateOfBirth?.Date ||
			!string.Equals(NormalizeGender(applicant.Gender), NormalizeGender(input.ApplicantGender), StringComparison.Ordinal) ||
			(!input.ExistingFamilyId.HasValue &&
				(!string.Equals(guardian?.FirstName, input.GuardianFirstName?.Trim(), StringComparison.OrdinalIgnoreCase) ||
				 !string.Equals(guardian?.LastName, Normalize(input.GuardianLastName), StringComparison.OrdinalIgnoreCase) ||
				 !string.Equals(guardian?.Email, Normalize(input.GuardianEmail)?.ToLowerInvariant(), StringComparison.OrdinalIgnoreCase) ||
				 guardian?.Relationship != input.GuardianRelationship)) ||
			(confirmation == null && guardian?.Mobile != phone) ||
			(input.ExistingFamilyId.HasValue && applicant.FamilyId != input.ExistingFamilyId.Value))
			throw new BusinessException(AdmissionErrorCodes.DirectRegistrationIdempotencyConflict,
				"This request ID was already used for different applicant or family details.");
		return AdmissionApplicationMapper.ToDto(application);
	}

	private static string? Normalize(string? value) =>
		string.IsNullOrWhiteSpace(value) ? null : value.Trim();

	private static string? NormalizeGender(string? value) =>
		Enum.TryParse<GenderEnum>(value, true, out var gender) && Enum.IsDefined(gender) ? gender.ToString() : Normalize(value);

}
