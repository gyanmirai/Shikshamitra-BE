using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Mail;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Common;
using ShikshaMitra.Students.Notifications;
using ShikshaMitra.Students.StudentEnrollments.Onboarding;
using ShikshaMitra.Students.ValueObjects;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.BlobStoring;
using ShikshaMitra.Students.Compliance;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Students.Records;
using ShikshaMitra.Students.StudentRecords;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public class AdmissionApplicationDecisionService(
	IRepository<AdmissionApplication, Guid> applicationRepository,
	IRepository<AdmissionApplicant, Guid> applicantRepository,
	IRepository<AdmissionFamily, Guid> familyRepository,
	IRepository<AdmissionGuardian, Guid> guardianRepository,
	IRepository<AdmissionCycle, Guid> cycleRepository,
	IRepository<AdmissionOffering, Guid> offeringRepository,
	IRepository<AdmissionApplicationStageInstance, Guid> stageRepository,
	IRepository<AdmissionApplicationWorkflowInstance, Guid> workflowRepository,
	IRepository<AdmissionApplicationDecisionHistory, Guid> historyRepository,
	IRepository<AdmissionActivity, Guid> activityRepository,
	IRepository<StudentOnboardingCase, Guid> onboardingRepository,
	IRepository<StudentOnboardingStep, Guid> stepRepository,
	IRepository<StudentOnboardingEvent, Guid> eventRepository,
	IRepository<StudentOnboardingPolicy, Guid> policyRepository,
	IStudentRepository studentRepository,
	IRepository<StudentEnrollment, Guid> enrollmentRepository,
	AdmissionDocumentHandoffService documentHandoff,
	AdmissionSeatRuntimeService seatRuntime,
	AdmissionApplicationScopeAccessService applicationScope,
	IAdmissionFinalizationConflictClassifier finalizationConflicts,
	AdmissionFeeSelectionAccessService feeSelection)
	: ApplicationService, ITransientDependency
{
	public async Task<AdmissionApplicationDto> MarkInReviewAsync(Guid id, AdmissionApplicationDecisionDto input)
	{
		await GetApplicationAsync(id);
		throw new BusinessException(AdmissionReviewErrorCodes.InvalidState, "Review is retired. Complete the admission stages and record the admission decision.");
	}

	public Task<AdmissionApplicationDto> ApproveAsync(Guid id, AdmissionApplicationDecisionDto input) =>
		ChangeAsync(id, input, application => application.Approve(CurrentUser.Id, input.Reason), "approve");

	public Task<AdmissionApplicationDto> RejectAsync(Guid id, AdmissionApplicationDecisionDto input) =>
		ChangeAsync(id, input, application => application.Reject(CurrentUser.Id, input.Reason ?? string.Empty), "reject");

	public async Task<AdmissionApplicationDto> ReconsiderAsync(Guid id, AdmissionApplicationDecisionDto input)
	{
		var application = await GetApplicationAsync(id);
		EnsureConcurrency(application, input.ConcurrencyStamp);
		if (application.Status != AdmissionApplicationStatus.Rejected || application.StudentId.HasValue ||
			application.OnboardingCaseId.HasValue || application.StudentEnrollmentId.HasValue || application.EnrolledStudentId.HasValue)
			throw new BusinessException(AdmissionErrorCodes.ApplicationDecisionInvalidState, "Only a rejected admission that has not been finalized can be reconsidered.");
		var reason = input.Reason?.Trim();
		if (string.IsNullOrWhiteSpace(reason) || reason.Length > 512)
			throw new BusinessException(AdmissionErrorCodes.ApplicationDecisionReasonRequired);
		var actor = CurrentUser.Id ?? throw new AbpAuthorizationException();
		var returns = LazyServiceProvider.LazyGetRequiredService<IRepository<ShikshaMitra.Students.Records.StudentRecordReturnHandoff, Guid>>();
		if (await returns.AnyAsync(x => x.AdmissionApplicationId == application.Id && x.TransitionId.HasValue))
			throw new BusinessException(AdmissionErrorCodes.ApplicationDecisionInvalidState,
				"This admission belongs to a cancelled Student Records return. Recover the return through Student Records.");
		var offering = await LazyServiceProvider.LazyGetRequiredService<AdmissionOfferingRuntimeService>().GetAvailableAsync(application.AdmissionOfferingId);
		if (offering.Cycle.Id != application.AdmissionCycleId)
			throw new BusinessException(AdmissionApplicationErrorCodes.OfferingNotAvailable);
		var workflow = await workflowRepository.FindAsync(item => item.ApplicationId == application.Id);
		if (workflow == null || workflow.WorkflowDefinitionId != application.WorkflowDefinitionId)
			throw new BusinessException(AdmissionErrorCodes.ApplicationDecisionInvalidState);
		var stages = await stageRepository.GetListAsync(item => item.WorkflowInstanceId == workflow.Id);
		var definitions = LazyServiceProvider.LazyGetRequiredService<IRepository<AdmissionWorkflowStageDefinition, Guid>>();
		AdmissionApplicationStageInstance stage;
		if (workflow.Status == AdmissionWorkflowInstanceStatus.Active)
			stage = await EnsureDecisionStageAsync(application);
		else if (workflow.Status == AdmissionWorkflowInstanceStatus.Completed && !application.CurrentStageInstanceId.HasValue)
		{
			var terminalIds = (await definitions.GetListAsync(item => item.WorkflowDefinitionId == application.WorkflowDefinitionId && item.IsTerminalStage))
				.Select(item => item.Id).ToHashSet();
			var completed = stages.Where(item => item.StageType == AdmissionWorkflowStageType.Approval &&
				item.Status == AdmissionRuntimeStageStatus.Completed && terminalIds.Contains(item.DefinitionStageId)).ToList();
			if (completed.Count != 1)
				throw new BusinessException(AdmissionErrorCodes.ApplicationDecisionInvalidState, "The completed admission decision could not be recovered safely.");
			stage = completed[0];
		}
		else throw new BusinessException(AdmissionErrorCodes.ApplicationDecisionInvalidState, "The original admission decision stage is unavailable.");
		var policy = LazyServiceProvider.LazyGetRequiredService<AdmissionPrincipalDecisionPolicy>();
		if (await policy.RequiresPrincipalAsync(application.WorkflowDefinitionId))
		{
			var definition = await definitions.GetAsync(stage.DefinitionStageId);
			if (!definition.IsTerminalStage)
				throw new BusinessException(AdmissionErrorCodes.ApplicationDecisionInvalidState);
			await policy.EnsurePrincipalAsync();
		}
		var previous = System.Text.Json.JsonSerializer.Serialize(new { application.Status, application.DecisionReason, application.DecisionAt,
			stage.CompletedAt, stage.CompletedBy, stage.CompletionReason, WorkflowCompletedAt = workflow.CompletedAt });
		if (workflow.Status == AdmissionWorkflowInstanceStatus.Completed)
		{
			workflow.ReopenDecision();
			stage.ReopenDecision();
			await workflowRepository.UpdateAsync(workflow, false);
			await stageRepository.UpdateAsync(stage, false);
		}
		application.Reconsider(stage.Id, actor, reason);
		await applicationRepository.UpdateAsync(application, false);
		await historyRepository.InsertAsync(new AdmissionApplicationDecisionHistory(GuidGenerator.Create(), CurrentTenant.Id,
			application.Id, application.Status, reason, actor, "reconsider", stage.Id, metadataJson: previous), false);
		await activityRepository.InsertAsync(LazyServiceProvider.LazyGetRequiredService<StudentJourneyAuditWriter>()
			.CreateActivity("AdmissionReconsidered", "Admission reconsidered", application.ApplicantId, application.Id, metadataJson: previous), false);
		await CurrentUnitOfWork!.SaveChangesAsync();
		return AdmissionApplicationMapper.ToDto(application);
	}

	public Task<AdmissionApplicationDto> WaitlistAsync(Guid id, AdmissionApplicationDecisionDto input) =>
		ChangeAsync(id, input, application => application.Waitlist(CurrentUser.Id, input.Reason ?? string.Empty), "waitlist");

	public async Task<AdmissionApplicationDto> IssueOfferAsync(Guid id, AdmissionApplicationDecisionDto input)
	{
		await EnsureOfferAvailableAsync(id);
		throw new BusinessException(AdmissionOfferStageErrorCodes.InvalidState);
	}

	public async Task<AdmissionApplicationDto> AcceptOfferAsync(Guid id, AdmissionApplicationDecisionDto input)
	{
		await EnsureOfferAvailableAsync(id);
		throw new BusinessException(AdmissionOfferStageErrorCodes.InvalidState);
	}

	public async Task<AdmissionApplicationDto> DeclineOfferAsync(Guid id, AdmissionApplicationDecisionDto input)
	{
		await EnsureOfferAvailableAsync(id);
		throw new BusinessException(AdmissionOfferStageErrorCodes.InvalidState);
	}

	public async Task<AdmissionFinalizationPreviewDto> GetFinalizationPreviewAsync(Guid id, bool forApproval = false)
	{
		var context = await LoadFinalizationContextAsync(id);
		var matches = await FindPossibleMatchesAsync(context.Applicant);
		var approvalReady = forApproval && await CanCompleteApprovalAsync(context);
		var items = BuildReadinessItems(context, matches, approvalReady, forApproval);
		if (!await LazyServiceProvider.LazyGetRequiredService<OnboardingRequirementSnapshotService>().CanDeferAsync(context.Application))
		{
			try { await feeSelection.EnsureSelectionAsync(context.Application); }
			catch (BusinessException exception) when (exception.Code == AdmissionFeeSelectionErrorCodes.Required)
			{ items.Add(Item("fee_structure", "Finance fee structure confirmed", false, exception.Message)); }
			try { await documentHandoff.EnsureCompleteAsync(context.Application); }
			catch (BusinessException exception) when (exception.Code is AdmissionDocumentErrorCodes.EvidenceRequired or AdmissionDocumentErrorCodes.InvalidPolicy)
			{ items.Add(Item("admission_documents", "Admission document evidence accepted", false, exception.Message)); }
		}
		try { await seatRuntime.EnsureApplicationCompleteAsync(context.Application); }
		catch (BusinessException exception) when (exception.Code is AdmissionSeatStageErrorCodes.CompletionRequired or AdmissionSeatStageErrorCodes.InvalidPolicy)
		{ items.Add(Item("admission_seat", "Admission seat confirmed", false, exception.Message)); }
		var permissions = LazyServiceProvider.LazyGetRequiredService<Volo.Abp.Authorization.Permissions.IPermissionChecker>();
		var canRequestReview = await permissions.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Students.Records_Changes.View) &&
			await permissions.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Students.Records_Changes.Create);
		return new AdmissionFinalizationPreviewDto
		{
			ApplicationId = id,
			PrimaryContact = ReadPrimaryContact(context),
			JoiningDate = AdmissionAdditionalStudentFieldCatalog.GetValue("Academic.JoiningDate", context.Applicant)?.ToString(),
			LinkedStudentId = context.Applicant.ExistingStudentId,
			IsReady = items.All(item => item.Passed),
			Items = items,
			CapturedStudentFields = AdmissionAdditionalStudentFieldCatalog.Metadata.Values.Select(field => new AdmissionCapturedStudentFieldDto
			{
				Key = field.Key, Label = field.DisplayName,
				Value = field.Key == "Applicant.ProfilePhoto" && AdmissionStudentProfileMapping.Read(context.Applicant, field.Key) != null
					? "Photo uploaded" : AdmissionStudentProfileMapping.Read(context.Applicant, field.Key) ?? string.Empty
			}).Where(field => !string.IsNullOrWhiteSpace(field.Value)).ToList(),
			CanApplyProfileFieldsDirectly = context.Applicant.ExistingStudentId.HasValue && matches.Any(student =>
				student.Id == context.Applicant.ExistingStudentId && CanApplyDirectly(student)),
			CanReviewProfileFields = canRequestReview || matches.Any(student => student.Id == context.Applicant.ExistingStudentId && CanApplyDirectly(student)),
			ProfileReviewDescription = "New students receive supported profile details. Existing pending students require confirmation. Active or former students use Student Records change requests; Aadhaar, APAAR, PEN and UDISE require separate Identity Compliance review.",
			PossibleMatches = matches.Where(student => !student.Restricted).Select(student => ToMatchDto(student, canRequestReview)).ToList()
		};
	}

	public Task<AdmissionFinalizationResultDto> FinalizeAsync(Guid id, FinalizeAdmissionApplicationDto input) =>
		WithFinalizationConflictsAsync(() => FinalizeCoreAsync(id, input, requireGuardianAttestation: true, input.ConfirmGuardianContactVerified));

	public Task<AdmissionFinalizationResultDto> ApproveAndFinalizeAsync(Guid id, ApproveAndFinalizeAdmissionApplicationDto input) =>
		WithFinalizationConflictsAsync(() => ApproveAndFinalizeCoreAsync(id, input));

	private async Task<AdmissionFinalizationResultDto> ApproveAndFinalizeCoreAsync(Guid id, ApproveAndFinalizeAdmissionApplicationDto input)
	{
		var context = await LoadFinalizationContextAsync(id);
		await EnsureFinalizationAuthorityAsync(context.Application);
		// Successful retries return the recorded result without replaying handoffs or audit writes.
		if (context.Application.Status == AdmissionApplicationStatus.AdmissionFinalized &&
			context.Application.StudentId is Guid studentId && context.Application.OnboardingCaseId is Guid caseId)
			return BuildResult(context.Application, studentId, caseId, false);
		EnsureConcurrency(context.Application, input.ConcurrencyStamp);
		var idempotencyKey = input.IdempotencyKey.Trim();
		var matches = await FindPossibleMatchesAsync(context.Applicant);
		var canCompleteApproval = await CanCompleteApprovalAsync(context);
		EnsureReadiness(BuildReadinessItems(context, matches, canCompleteApproval, forApproval: true));
		EnsureDuplicateResolution(context.Applicant, input, matches);
		if (canCompleteApproval)
		{
			if (context.Application.Status != AdmissionApplicationStatus.Approved)
				await ApproveAsync(id, new AdmissionApplicationDecisionDto { ConcurrencyStamp = input.ConcurrencyStamp });
			await LazyServiceProvider.LazyGetRequiredService<AdmissionApplicationWorkflowService>().AdvanceAsync(id,
				new AdvanceAdmissionWorkflowDto
				{
					ExpectedCurrentStageInstanceId = context.Application.CurrentStageInstanceId!.Value,
					ConcurrencyStamp = context.Application.ConcurrencyStamp,
					IdempotencyKey = "approve-finalize:" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(idempotencyKey)))
				});
		}
		// The same tracked application/workflow carries authoritative advancement and its new stamp.
		var options = new AdmissionFinalizationOptionsDto
		{
			ConcurrencyStamp = context.Application.ConcurrencyStamp, IdempotencyKey = idempotencyKey,
			ExistingStudentId = input.ExistingStudentId, ConfirmCreateNew = input.ConfirmCreateNew,
			ApplyStudentProfileFields = input.ApplyStudentProfileFields
		};
		return await FinalizeCoreAsync(id, options, requireGuardianAttestation: false, guardianContactVerified: false, context, matches);
	}

	private async Task<AdmissionFinalizationResultDto> WithFinalizationConflictsAsync(Func<Task<AdmissionFinalizationResultDto>> command)
	{
		try
		{
			return await command();
		}
		catch (Exception exception) when (finalizationConflicts.IsStudentIdentityConflict(exception))
		{
			// Includes hidden/deleted Students and racing requests, without disabling tenant filters.
			throw new BusinessException(AdmissionApplicantErrorCodes.ReservedStudentIdConflict,
				innerException: exception);
		}
		catch (Exception exception) when (finalizationConflicts.IsConcurrentFinalization(exception))
		{
			throw new BusinessException(StudentOnboardingErrorCodes.ConcurrencyConflict,
				innerException: exception);
		}
	}

	private async Task<AdmissionFinalizationResultDto> FinalizeCoreAsync(Guid id, AdmissionFinalizationOptionsDto input,
		bool requireGuardianAttestation, bool guardianContactVerified, FinalizationContext? loadedContext = null,
		List<StudentMatchRow>? loadedMatches = null)
	{
		var context = loadedContext ?? await LoadFinalizationContextAsync(id);
		if (loadedContext == null) await EnsureFinalizationAuthorityAsync(context.Application);
		var returnService = LazyServiceProvider.LazyGetRequiredService<ShikshaMitra.Students.Records.StudentRecordAdmissionReturnService>();
		var reviewedReturn = context.Application.Status == AdmissionApplicationStatus.AdmissionFinalized ? null : await returnService.ValidateFinalizationAsync(context.Application, context.Applicant);

		if (context.Application.Status == AdmissionApplicationStatus.AdmissionFinalized &&
		    context.Application.StudentId.HasValue && context.Application.OnboardingCaseId.HasValue)
		{
			await documentHandoff.LinkAsync(context.Application,
				await studentRepository.GetAsync(context.Application.StudentId.Value));
			await LazyServiceProvider.LazyGetRequiredService<ShikshaMitra.Finance.Fees.Collections.IAdmissionFinanceIntegration>()
				.LinkFinalizedStudentAsync(context.Application.Id, context.Application.StudentId.Value);
			await CurrentUnitOfWork!.SaveChangesAsync();
			return BuildResult(context.Application, context.Application.StudentId.Value,
				context.Application.OnboardingCaseId.Value, false);
		}

		var existingCase = await onboardingRepository.FindAsync(item => item.ApplicationId == id);
		var idempotentCase = await onboardingRepository.FindAsync(item => item.IdempotencyKey == input.IdempotencyKey);
		if (idempotentCase != null && idempotentCase.ApplicationId != id)
			throw new BusinessException(StudentOnboardingErrorCodes.ConcurrencyConflict)
				.WithData("Reason", "The idempotency key has already been used for another application.");
		existingCase ??= idempotentCase;
		if (existingCase != null)
		{
			if (!await LazyServiceProvider.LazyGetRequiredService<OnboardingRequirementSnapshotService>().CanDeferAsync(context.Application))
			{
				await feeSelection.EnsureSelectionAsync(context.Application);
				await documentHandoff.EnsureCompleteAsync(context.Application);
			}
			await seatRuntime.EnsureApplicationCompleteAsync(context.Application);
			context.Applicant.LinkStudent(existingCase.StudentId);
			FinalizeApplication(context, existingCase.StudentId, existingCase.Id, existingCase.CreationTime);
			await documentHandoff.LinkAsync(context.Application, await studentRepository.GetAsync(existingCase.StudentId));
			await applicantRepository.UpdateAsync(context.Applicant, false);
			await applicationRepository.UpdateAsync(context.Application, false);
			await CurrentUnitOfWork!.SaveChangesAsync();
			await LazyServiceProvider.LazyGetRequiredService<ShikshaMitra.Finance.Fees.Collections.IAdmissionFinanceIntegration>()
				.LinkFinalizedStudentAsync(context.Application.Id, existingCase.StudentId);
			await CurrentUnitOfWork!.SaveChangesAsync();
			return BuildResult(context.Application, existingCase.StudentId, existingCase.Id, false);
		}
		if (string.IsNullOrWhiteSpace(input.ConcurrencyStamp))
			throw new BusinessException(StudentOnboardingErrorCodes.ConcurrencyConflict);
		EnsureConcurrency(context.Application, input.ConcurrencyStamp);

		var matches = loadedMatches ?? await FindPossibleMatchesAsync(context.Applicant);
		EnsureReadiness(BuildReadinessItems(context, matches, forApproval: !requireGuardianAttestation));
		if (requireGuardianAttestation && !guardianContactVerified)
			throw new BusinessException(StudentOnboardingErrorCodes.GuardianContactUnverified);
		if (!await LazyServiceProvider.LazyGetRequiredService<OnboardingRequirementSnapshotService>().CanDeferAsync(context.Application))
		{
			await feeSelection.EnsureSelectionAsync(context.Application);
			await documentHandoff.EnsureCompleteAsync(context.Application);
		}
		await seatRuntime.EnsureApplicationCompleteAsync(context.Application);

		EnsureDuplicateResolution(context.Applicant, input, matches);
		var selectedStudentId = context.Applicant.ExistingStudentId ?? input.ExistingStudentId;

		// Determine the pinned document requirements before profile writes can flush a new
		// Student. Reuse this prepared snapshot when creating the case below.
		var requirementSnapshots = LazyServiceProvider.LazyGetRequiredService<OnboardingRequirementSnapshotService>();
		var documentPolicies = await requirementSnapshots.PrepareDocumentPoliciesAsync(context.Application);

		Student student;
		var reusedExistingStudent = selectedStudentId.HasValue;
		if (selectedStudentId.HasValue)
		{
			student = await studentRepository.FindAsync(selectedStudentId.Value) ??
				throw new BusinessException(StudentOnboardingErrorCodes.ExistingStudentInvalid);
			await LazyServiceProvider.LazyGetRequiredService<StudentScopeAccessService>().EnsureCanAccessStudentAsync(student, nameof(FinalizeAsync));
			if (student.Status == StudentLifeCycleStatusEnum.Left && reviewedReturn == null)
				throw new BusinessException("Students:Records:InvalidReturnApplication");
			if (reviewedReturn == null)
			{
				AdmissionAdditionalStudentFieldCatalog.CopyToStudent(context.Applicant, student);
				await studentRepository.UpdateAsync(student, false);
			}
			if (input.ApplyStudentProfileFields)
			{
				await ValidateCapturedSiblingsAsync(context.Applicant, student);
				if (CanApplyDirectly(student))
				{
					student = await studentRepository.GetWithDetailsAsync(student.Id) ?? student;
					await ApplyNewProfileAsync(context.Applicant, student);
					await studentRepository.UpdateAsync(student, false);
				}
				else await LazyServiceProvider.LazyGetRequiredService<AdmissionStudentProfileReviewService>().SubmitAsync(context.Application, context.Applicant, student);
			}
		}
		else
		{
			if (await studentRepository.AnyAsync(item => item.Id == context.Applicant.ReservedStudentId))
				throw new BusinessException(AdmissionApplicantErrorCodes.ReservedStudentIdConflict);
			if (!AdmissionPrimaryContactSelection.HasSelection(context.Applicant))
				await LazyServiceProvider.LazyGetRequiredService<AdmissionApplicationFormService>()
					.RecoverFirstParentContactAsync(context.Application, context.Applicant);
			student = CreateStudent(context);
			await studentRepository.InsertAsync(student, false);
			await ApplyNewProfileAsync(context.Applicant, student);
		}

		if (await enrollmentRepository.AnyAsync(item =>
			item.StudentId == student.Id && item.AcademicYearId == context.Cycle.AcademicYearId && item.IsActive))
			throw new BusinessException(StudentOnboardingErrorCodes.EnrollmentAlreadyExists);
		if (await onboardingRepository.AnyAsync(item =>
			item.StudentId == student.Id && item.AcademicYearId == context.Cycle.AcademicYearId &&
			item.Status != StudentOnboardingStatus.Cancelled && (reviewedReturn == null || item.Status != StudentOnboardingStatus.Completed)))
			throw new BusinessException(StudentOnboardingErrorCodes.OnboardingAlreadyExists);

		var now = DateTime.UtcNow;
		var policy = await ResolvePolicyAsync(context.Cycle.AcademicYearId, context.Offering.Id, context.Offering.StandardId);
		var onboardingCase = new StudentOnboardingCase(
			GuidGenerator.Create(), CurrentTenant.Id, context.Application.Id, context.Applicant.Id, student.Id,
			context.Offering.Id, context.Cycle.AcademicYearId, context.Offering.BoardId, context.Offering.MediumId,
			context.Offering.StageId, context.Offering.StandardId, input.IdempotencyKey, guardianContactVerified ? now : null,
			now.AddHours(policy?.SlaHours ?? 72));
		onboardingCase.SetCampusId(context.Offering.CampusId);
		onboardingCase.ExtraProperties["DocumentPoliciesSnapshot"] = documentPolicies;
		await requirementSnapshots.CaptureAsync(onboardingCase);
		if (reviewedReturn != null)
		{
			onboardingCase.SetAdmissionRoute("Returning student");
			onboardingCase.ExtraProperties["RecordReturnTransitionId"] = reviewedReturn.TransitionId!.Value.ToString("D");
			onboardingCase.ExtraProperties["RecordReturnHandoffId"] = reviewedReturn.Id.ToString("D");
		}
		await onboardingRepository.InsertAsync(onboardingCase, false);
		await CreateDefaultStepsAsync(onboardingCase, policy, student, now);

		context.Applicant.LinkStudent(student.Id);
		FinalizeApplication(context, student.Id, onboardingCase.Id, now);
		await documentHandoff.LinkAsync(context.Application, student);
		await applicantRepository.UpdateAsync(context.Applicant, false);
		await applicationRepository.UpdateAsync(context.Application, false);
		await historyRepository.InsertAsync(new AdmissionApplicationDecisionHistory(GuidGenerator.Create(),
			CurrentTenant.Id, context.Application.Id, AdmissionApplicationStatus.AdmissionFinalized,
			"Admission finalized and transferred to Student Onboarding", CurrentUser.Id), false);
		await activityRepository.InsertAsync(LazyServiceProvider.LazyGetRequiredService<StudentJourneyAuditWriter>().CreateActivity("AdmissionFinalized", "Student identity linked and onboarding case created",
			context.Applicant.Id, context.Application.Id), false);
		await eventRepository.InsertAsync(LazyServiceProvider.LazyGetRequiredService<StudentJourneyAuditWriter>().CreateOnboardingEvent(onboardingCase.Id, "CaseCreated", "Admission finalized; onboarding responsibility started."), false);
		await CurrentUnitOfWork!.SaveChangesAsync();
		await LazyServiceProvider.LazyGetRequiredService<ShikshaMitra.Finance.Fees.Collections.IAdmissionFinanceIntegration>()
			.LinkFinalizedStudentAsync(context.Application.Id, student.Id);
		await CurrentUnitOfWork!.SaveChangesAsync();
		await LazyServiceProvider.LazyGetRequiredService<StudentLifecycleNotificationCapture>()
			.CaptureAsync(StudentNotificationEventKeys.OnboardingCaseReady, onboardingCase.Id);

		return BuildResult(context.Application, student.Id, onboardingCase.Id, reusedExistingStudent);
	}

	[Obsolete("Admissions finalization no longer creates StudentEnrollment rows.")]
	public Task<AdmissionEnrollmentResultDto> EnrollAsync(Guid id, EnrollAdmissionApplicationDto input) =>
		throw new BusinessException(StudentOnboardingErrorCodes.LegacyEnrollDisabled)
			.WithData("Replacement", $"/api/student/enrollment/admissions/applications/{id}/finalize");

	[Obsolete("Placement choices belong to Student Onboarding.")]
	public Task<AdmissionEnrollmentOptionsDto> GetEnrollmentOptionsAsync(Guid id) =>
		throw new BusinessException(StudentOnboardingErrorCodes.LegacyEnrollDisabled)
			.WithData("Replacement", "/api/student/onboarding");

	public async Task<List<AdmissionApplicationDecisionHistoryDto>> GetDecisionHistoryAsync(Guid id)
	{
		await GetApplicationAsync(id);
		var rows = await historyRepository.GetListAsync(item => item.ApplicationId == id);
		var actorNames = await LazyServiceProvider.LazyGetRequiredService<AdmissionInquiryPeopleService>()
			.GetNamesAsync(rows.Where(item => item.ActorId.HasValue).Select(item => item.ActorId!.Value));
		return rows.OrderByDescending(item => item.OccurredAt).Select(item => new AdmissionApplicationDecisionHistoryDto
		{
			Id = item.Id, Status = item.Status, Reason = item.Reason, ActorId = item.ActorId, Action = item.Action,
			ActorName = item.ActorId.HasValue && actorNames.TryGetValue(item.ActorId.Value, out var actorName) ? actorName : null,
			OccurredAt = item.OccurredAt
		}).ToList();
	}

	private async Task CreateDefaultStepsAsync(StudentOnboardingCase onboardingCase, StudentOnboardingPolicy? policy, Student student, DateTime now)
	{
		var offeringSnapshot = onboardingCase.ExtraProperties.ContainsKey("ReadinessRulesSnapshot");
		var documentsReady = offeringSnapshot && await LazyServiceProvider.LazyGetRequiredService<OnboardingRequirementSnapshotService>()
			.DocumentsReadyAsync(onboardingCase, await applicationRepository.GetAsync(onboardingCase.ApplicationId));
		for (var index = 0; index < StudentOnboardingStepKeys.Defaults.Length; index++)
		{
			var definition = StudentOnboardingStepKeys.Defaults[index];
			var required = IsRequired(definition.Key, policy);
            if (onboardingCase.ExtraProperties.ContainsKey("ReadinessRulesSnapshot") && definition.Key is
                StudentOnboardingStepKeys.Identity or StudentOnboardingStepKeys.Family or StudentOnboardingStepKeys.Communication or StudentOnboardingStepKeys.MedicalAndPreviousSchool)
                required = false;
            if (onboardingCase.ExtraProperties.ContainsKey("ReadinessRulesSnapshot") && definition.Key == StudentOnboardingStepKeys.Documents) required = true;
			if (AutomaticOnboardingReadinessRules.CanAdopt(onboardingCase) && definition.Key == StudentOnboardingStepKeys.Identity)
				required = true;
			var initialStatus = required ? StudentOnboardingStepStatus.Pending : StudentOnboardingStepStatus.NotRequired;
			var step = new StudentOnboardingStep(GuidGenerator.Create(), CurrentTenant.Id, onboardingCase.Id,
				definition.Key, definition.Label, index + 1, required, initialStatus);
			if (definition.Key == StudentOnboardingStepKeys.Identity && required)
			{
				if (AutomaticOnboardingReadinessRules.CanAdopt(onboardingCase) && !AutomaticOnboardingReadinessRules.HasCompleteIdentity(student))
					step.Block("Complete the Student name, date of birth, and gender.");
				else
					step.Complete(CurrentUser.Id, now, "Core identity verified during admission finalization.");
			}
			if (definition.Key == StudentOnboardingStepKeys.Documents && documentsReady)
				step.Complete(CurrentUser.Id, now, "Applicable Offering documents verified during admission finalization.");
			await stepRepository.InsertAsync(step, false);
		}
        if (onboardingCase.ExtraProperties.TryGetValue("ReadinessRulesSnapshot", out var snapshot) && snapshot is string json)
        {
            using var saved = System.Text.Json.JsonDocument.Parse(json);
            if (OnboardingRuleConfiguration.Text(saved.RootElement, "approvalMode") == "always")
                await stepRepository.InsertAsync(new StudentOnboardingStep(GuidGenerator.Create(), CurrentTenant.Id, onboardingCase.Id,
                    StudentOnboardingStepKeys.ApprovalReview, "Onboarding approval", 85, true), false);
        }
	}

	private async Task<StudentOnboardingPolicy?> ResolvePolicyAsync(Guid academicYearId, Guid offeringId, Guid standardId)
	{
		var policies = await policyRepository.GetListAsync(item => item.AcademicYearId == academicYearId && item.IsActive);
		return policies
			.OrderByDescending(item => item.OfferingId == offeringId && item.StandardId == standardId)
			.ThenByDescending(item => item.OfferingId == offeringId)
			.ThenByDescending(item => item.StandardId == standardId)
			.ThenByDescending(item => !item.OfferingId.HasValue && !item.StandardId.HasValue)
			.FirstOrDefault(item =>
				(item.OfferingId == offeringId || !item.OfferingId.HasValue) &&
				(item.StandardId == standardId || !item.StandardId.HasValue));
	}

	private static bool IsRequired(string key, StudentOnboardingPolicy? policy) => key switch
	{
		StudentOnboardingStepKeys.Identity => true,
		StudentOnboardingStepKeys.Family => policy?.RequireFamilyDetails ?? true,
		StudentOnboardingStepKeys.Communication => policy?.RequireCommunicationDetails ?? true,
		StudentOnboardingStepKeys.Documents => policy?.RequireDocuments ?? true,
		StudentOnboardingStepKeys.MedicalAndPreviousSchool => policy?.RequireMedicalDetails ?? false,
		StudentOnboardingStepKeys.PlacementAndSeat => true,
		StudentOnboardingStepKeys.IdentifiersAndRoll => true,
		StudentOnboardingStepKeys.FinanceAccountsServices => false,
		StudentOnboardingStepKeys.FinalReadiness => true,
		_ => true
	};

	private async Task<List<StudentMatchRow>> FindPossibleMatchesAsync(AdmissionApplicant applicant)
	{
		if (applicant.ExistingStudentId.HasValue)
		{
			var linked = await studentRepository.FindAsync(applicant.ExistingStudentId.Value);
			if (linked != null) await LazyServiceProvider.LazyGetRequiredService<StudentScopeAccessService>().EnsureCanAccessStudentAsync(linked, nameof(FindPossibleMatchesAsync));
			if (linked != null)
			{
				var policy = (await LazyServiceProvider.LazyGetRequiredService<StudentRecordsPolicyResolver>().ResolveAsync(linked.AcademicYearId)).Policy;
				var roles = await LazyServiceProvider.LazyGetRequiredService<StudentRecordsAccessService>().GetDatabaseRoleNamesAsync();
				if (StudentRecordVisibility.IsMasked(policy, "general", roles)) return [new StudentMatchRow { Restricted = true }];
			}
			return linked == null ? [] : [new StudentMatchRow
			{
				Id = linked.Id, FirstName = linked.FirstName, MiddleName = linked.MiddleName, LastName = linked.LastName,
				DateOfBirth = linked.AdditionalDetail?.DateOfBirth, Status = linked.Status,
				GrNumber = linked.GrNumber, GrNo = linked.GrNo, AcademicYearId = linked.AcademicYearId
			}];
		}

		var normalizedFirstName = applicant.FirstName.Trim().ToLower();
		var normalizedLastName = applicant.LastName?.Trim().ToLower();
		var normalizedFullName = string.Join(" ", new[] { applicant.FirstName, applicant.MiddleName, applicant.LastName }
			.Where(value => !string.IsNullOrWhiteSpace(value)).Select(value => value!.Trim())).ToLowerInvariant();
		var query = (await studentRepository.GetQueryableWithoutAutoIncludesAsync()).Where(student => student.TenantId == CurrentTenant.Id);
		var matchBirthDate = applicant.DateOfBirth.HasValue;
		query = query.Where(student =>
			student.FirstName != null && student.FirstName.ToLower() == normalizedFirstName &&
			(normalizedLastName == null || student.LastName != null && student.LastName.ToLower() == normalizedLastName) ||
			// Compare complete names as well: a full-name answer must match an existing
			// split-name identity, without guessing or changing anybody's saved name parts.
			((student.FirstName ?? "").Trim() +
				(student.MiddleName == null || student.MiddleName.Trim() == "" ? "" : " " + student.MiddleName.Trim()) +
				(student.LastName == null || student.LastName.Trim() == "" ? "" : " " + student.LastName.Trim()))
				.Trim().ToLower() == normalizedFullName);
		if (matchBirthDate) query = await studentRepository.FilterAdmissionMatchBirthDateAsync(query, applicant.DateOfBirth!.Value.Date);
		var scoped = await LazyServiceProvider.LazyGetRequiredService<StudentScopeAccessService>().ApplyCurrentUserScopeAsync(query);
		var visibility = await LazyServiceProvider.LazyGetRequiredService<StudentDivisionListMasking>().ResolveAsync(scoped);
		var visibleIds = visibility.RestrictIdentitySearch(scoped, includeContactMask: true).Select(student => student.Id);
		var results = new List<StudentMatchRow>();
		var hasRestricted = false;
		const int pageSize = 200;
		for (var skip = 0; ; skip += pageSize)
		{
			var candidates = await AsyncExecuter.ToListAsync(query.OrderBy(student => student.Id).Skip(skip).Take(pageSize)
			.Select(student => new StudentMatchRow
			{
				Id = student.Id, FirstName = student.FirstName, MiddleName = student.MiddleName, LastName = student.LastName,
				DateOfBirth = matchBirthDate && student.AdditionalDetail != null ? student.AdditionalDetail.DateOfBirth : null,
				Status = student.Status, GrNumber = student.GrNumber, GrNo = student.GrNo, AcademicYearId = student.AcademicYearId,
				Restricted = !visibleIds.Contains(student.Id)
			}));
			foreach (var candidate in candidates.Where(candidate => !matchBirthDate || candidate.DateOfBirth?.Date == applicant.DateOfBirth!.Value.Date))
			{
				if (candidate.Restricted) hasRestricted = true;
				else if (results.Count < 10) results.Add(candidate);
			}
			if (candidates.Count < pageSize || hasRestricted && results.Count == 10) break;
		}
		if (hasRestricted) results.Add(new StudentMatchRow { Restricted = true });
		return results;
	}

	private static AdmissionStudentMatchDto ToMatchDto(StudentMatchRow student, bool canRequestReview) => new()
	{
		CanApplyProfileFieldsDirectly = CanApplyDirectly(student),
		CanReviewProfileFields = CanApplyDirectly(student) || canRequestReview,
		StudentId = student.Id,
		StudentName = string.Join(" ", new[] { student.FirstName, student.MiddleName, student.LastName }
			.Where(value => !string.IsNullOrWhiteSpace(value))),
		DateOfBirth = student.DateOfBirth?.UtcDateTime,
		Status = student.Status,
		GrNumber = student.GrNumber ?? student.GrNo?.ToString(),
		AcademicYearId = student.AcademicYearId
	};

	private static bool CanApplyDirectly(Student student) => student.Status is StudentLifeCycleStatusEnum.Admission or StudentLifeCycleStatusEnum.Registration;
	private static bool CanApplyDirectly(StudentMatchRow student) => student.Status is StudentLifeCycleStatusEnum.Admission or StudentLifeCycleStatusEnum.Registration;
	private async Task ApplyNewProfileAsync(AdmissionApplicant applicant, Student student)
	{
		await ValidateCapturedSiblingsAsync(applicant, student);
		AdmissionStudentProfileMapping.Apply(applicant, student);
		await LazyServiceProvider.LazyGetRequiredService<StudentIdentityComplianceAppService>().CaptureAdmissionIdentityAsync(student,
			AdmissionStudentProfileMapping.Read(applicant, "Identity.AadhaarNumber"), AdmissionStudentProfileMapping.Read(applicant, "Identity.ApaarId"),
			AdmissionStudentProfileMapping.Read(applicant, "Identity.PenNumber"), AdmissionStudentProfileMapping.Read(applicant, "Identity.UdiseStudentCode"),
			AdmissionStudentProfileMapping.Read(applicant, "Identity.DocumentName"));
		var photo = AdmissionStudentProfileMapping.Read(applicant, "Applicant.ProfilePhoto");
		if (string.IsNullOrWhiteSpace(photo)) return;
		var decoded = AdmissionStudentPhoto.Decode(photo);
		var blobName = $"students/{CurrentTenant.Id}/{student.Id}/photo{decoded.Extension}";
		await LazyServiceProvider.LazyGetRequiredService<IBlobContainer>().SaveAsync(blobName, decoded.Content, overrideExisting: true);
		student.SetPhotoBlobName(blobName);
	}

	private async Task ValidateCapturedSiblingsAsync(AdmissionApplicant applicant, Student student)
	{
		var value = AdmissionStudentProfileMapping.Read(applicant, "Family.SiblingStudentIds");
		if (string.IsNullOrWhiteSpace(value)) return;
		var siblings = AdmissionStudentProfileMapping.ReadSiblings(value) ?? [];
		if (siblings.Contains(student.Id) || !await LazyServiceProvider.LazyGetRequiredService<AdmissionFormDataSourceRegistry>().AreSiblingIdsAllowedAsync(siblings))
			throw new BusinessException("Admissions:InvalidSiblingSelection");
	}

	private List<AdmissionFinalizationReadinessItemDto> BuildReadinessItems(
		FinalizationContext context, IReadOnlyCollection<StudentMatchRow> matches, bool canCompleteApproval = false,
		bool forApproval = false)
	{
		var application = context.Application;
		var applicant = context.Applicant;
		var decisionReady = application.Status == AdmissionApplicationStatus.Approved || canCompleteApproval;
		var identityReady = StudentCoreIdentityRules.IsComplete(applicant.FirstName, applicant.DateOfBirth,
			StudentCoreIdentityRules.ReadGender(applicant.Gender));
		var primaryContact = forApproval ? ReadPrimaryContact(context) : null;
		var guardianReady = context.Guardian != null &&
			(AdmissionInquiryPhoneValidator.IsValidIndianMobile(context.Guardian.Mobile) ||
			 MailAddress.TryCreate(context.Guardian.Email, out _)) &&
			(!forApproval || primaryContact != null &&
				(AdmissionInquiryPhoneValidator.IsValidIndianMobile(primaryContact.Mobile) || MailAddress.TryCreate(primaryContact.Email, out _)));
		var workflowReady = canCompleteApproval || context.Workflow?.Status == AdmissionWorkflowInstanceStatus.Completed &&
			!application.CurrentStageInstanceId.HasValue;
		List<AdmissionFinalizationReadinessItemDto> items =
		[
			Item("decision", canCompleteApproval ? "Admission ready for approval" : "Admission approved", decisionReady,
				decisionReady ? "Ready" : "Approve the admission decision before finalizing."),
			Item("workflow", canCompleteApproval ? "Final admission decision stage ready" : "Admission workflow completed", workflowReady, workflowReady ? "Ready" : "Complete the admission workflow first."),
			Item("identity", "Core identity complete", identityReady, identityReady ? "Ready" : AdmissionSubmissionIdentityValidator.MissingDetails(applicant)),
			Item("guardian", "Primary guardian contact valid", guardianReady, guardianReady ? forApproval ? "Saved primary contact is valid. Contact ownership is not verified by this action." : "Verification confirmation is required when finalizing." : "Enter a valid 10-digit Indian mobile number or email for the primary guardian."),
			Item("duplicate_resolution", "Student identity resolved", applicant.ExistingStudentId.HasValue || matches.Count == 0,
				applicant.ExistingStudentId.HasValue ? "Existing Student is already linked." : matches.Any(match => match.Restricted) ? "A possible existing Student requires review by authorized staff before creating a new record." : matches.Count == 0 ? "No exact identity matches found." : $"{matches.Count} possible match(es) require a staff decision.")
		];
		try { AdmissionPrimaryContactSelection.EnsureReady(applicant); }
		catch (BusinessException exception) when (exception.Code == AdmissionInquiryManagementErrorCodes.InvalidInput)
		{
			items.Add(Item("guardian_responsibility", "Guardian responsibility confirmed", false, exception.Message));
		}
		// Typed-parent records may still recover accepted answers during finalization. Only project
		// unambiguous new legacy identities here; preview must never mutate the tracked applicant.
		if (identityReady && guardianReady && !applicant.ExistingStudentId.HasValue && matches.Count == 0 &&
			!AdmissionSiblingParentSelection.HasParentFlowProvenance(applicant))
		{
			try { AdmissionStudentProfileMapping.Apply(applicant, CreateStudent(context)); }
			catch (BusinessException exception) when (exception.Code == "Students:Family:MainContactInvalid")
			{
				items.Add(Item("family_contact", "Main school contact valid", false,
					"Choose a saved parent or guardian as the main school contact. Review the family details before finalizing admission."));
			}
		}
		return items;
	}

	private static void EnsureReadiness(IEnumerable<AdmissionFinalizationReadinessItemDto> items)
	{
		var blockers = items.Where(item => item.Key != "duplicate_resolution" && !item.Passed).ToList();
		if (blockers.Count > 0)
			throw new BusinessException(StudentOnboardingErrorCodes.FinalizationNotReady)
				.WithData("Blockers", string.Join(", ", blockers.Select(item => item.Label)));
	}

	private static void EnsureDuplicateResolution(AdmissionApplicant applicant, AdmissionFinalizationOptionsDto input,
		IReadOnlyCollection<StudentMatchRow> matches)
	{
		var selected = applicant.ExistingStudentId ?? input.ExistingStudentId;
		if (selected.HasValue && input.ConfirmCreateNew)
			throw new BusinessException(StudentOnboardingErrorCodes.DuplicateResolutionRequired);
		if (!selected.HasValue && matches.Any(match => match.Restricted))
			throw new BusinessException(StudentOnboardingErrorCodes.DuplicateResolutionRequired);
		if (!selected.HasValue && matches.Count > 0 && !input.ConfirmCreateNew)
			throw new BusinessException(StudentOnboardingErrorCodes.DuplicateResolutionRequired).WithData("CandidateCount", matches.Count);
		if (input.ExistingStudentId.HasValue && !matches.Any(match => !match.Restricted && match.Id == input.ExistingStudentId.Value))
			throw new BusinessException(StudentOnboardingErrorCodes.ExistingStudentInvalid);
	}

	private async Task<bool> CanCompleteApprovalAsync(FinalizationContext context)
	{
		if (context.Workflow?.Status != AdmissionWorkflowInstanceStatus.Active ||
			context.Application.CurrentStageInstanceId is not Guid currentStageId ||
			context.Application.Status is not (AdmissionApplicationStatus.Submitted or AdmissionApplicationStatus.InReview or
				AdmissionApplicationStatus.Waitlisted or AdmissionApplicationStatus.Approved)) return false;
		var stage = await stageRepository.FindAsync(currentStageId);
		if (stage?.WorkflowInstanceId != context.Workflow.Id || stage.Status != AdmissionRuntimeStageStatus.Active ||
			stage.StageType != AdmissionWorkflowStageType.Approval) return false;
		var definition = await LazyServiceProvider.LazyGetRequiredService<IRepository<AdmissionWorkflowStageDefinition, Guid>>()
			.FindAsync(stage.DefinitionStageId);
		// Nonterminal approvals may route conditionally to further required work; never consume them here.
		return definition?.WorkflowDefinitionId == context.Application.WorkflowDefinitionId && definition.IsTerminalStage;
	}

	private static AdmissionFinalizationPrimaryContactDto? ReadPrimaryContact(FinalizationContext context)
	{
		var selected = AdmissionFamilyContactCapture.ReadMainContact(context.Applicant);
		if (selected != null && (!string.IsNullOrWhiteSpace(selected.FullName) ||
			!string.IsNullOrWhiteSpace(selected.Mobile) || !string.IsNullOrWhiteSpace(selected.Email)))
			return new() { Name = selected.FullName, Mobile = selected.Mobile, Email = selected.Email, Relationship = selected.Relationship };
		return context.Guardian == null ? null : new()
		{
			Name = string.Join(" ", new[] { context.Guardian.FirstName, context.Guardian.LastName }.Where(value => !string.IsNullOrWhiteSpace(value))),
			Mobile = context.Guardian.Mobile, Email = context.Guardian.Email
		};
	}

	private static AdmissionFinalizationReadinessItemDto Item(string key, string label, bool passed, string detail) =>
		new() { Key = key, Label = label, Passed = passed, Detail = detail };

	private static void FinalizeApplication(FinalizationContext context, Guid studentId, Guid caseId, DateTime finalizedAt)
	{
		context.Application.FinalizeApprovedAdmission(studentId, caseId, finalizedAt);
	}


	private Student CreateStudent(FinalizationContext context)
	{
		var gender = StudentCoreIdentityRules.ReadGender(context.Applicant.Gender);
		if (!context.Applicant.DateOfBirth.HasValue || !gender.HasValue || context.Guardian == null)
			throw new BusinessException(StudentOnboardingErrorCodes.CoreIdentityIncomplete);
		var applicant = context.Applicant;
		var guardian = context.Guardian;
		var student = Student.CreateDirectRegistration(applicant.ReservedStudentId, CurrentTenant.Id,
			applicant.FirstName, applicant.MiddleName, applicant.LastName, context.Cycle.AcademicYearId,
			context.Offering.BoardId, context.Offering.MediumId, context.Offering.StageId, null, null,
			applicant.DateOfBirth.Value, gender.Value, guardian.Mobile, email: guardian.Email,
			address1: applicant.AddressLine1, address2: applicant.AddressLine2, city: applicant.City,
			state: string.IsNullOrWhiteSpace(applicant.State) ? null : new State(applicant.State, string.Empty),
			country: string.IsNullOrWhiteSpace(applicant.Country) ? null : new Country(applicant.Country, string.Empty),
			pincode: applicant.PostalCode);
		var explicitParent = AdmissionPrimaryContactSelection.HasSelection(applicant) &&
			AdmissionPrimaryContactSelection.ReadRelationship(applicant) is "father" or "mother";
		if (!AdmissionSiblingParentSelection.IsParentFlow(applicant) && !explicitParent)
			student.UpdateFamilyInfo(null, null, new ParentGuardianDetails(
				$"{guardian.FirstName} {guardian.LastName}".Trim(), null, null, guardian.Email, guardian.Mobile,
				null, null, null, null, null, null, null, null), null);
		AdmissionAdditionalStudentFieldCatalog.CopyToStudent(applicant, student);
		student.MoveToAdmission();
		return student;
	}

	private async Task<FinalizationContext> LoadFinalizationContextAsync(Guid id)
	{
		var application = await GetApplicationAsync(id);
		var applicant = await applicantRepository.FindAsync(application.ApplicantId) ??
			throw new EntityNotFoundException(typeof(AdmissionApplicant), application.ApplicantId);
		var family = applicant.FamilyId == Guid.Empty ? null : await familyRepository.FindAsync(applicant.FamilyId);
		var guardian = family?.PrimaryGuardianId.HasValue == true
			? await guardianRepository.FindAsync(family.PrimaryGuardianId.Value)
			: await guardianRepository.FindAsync(item => item.FamilyId == applicant.FamilyId && item.IsPrimaryContact);
		if (AdmissionSiblingFamilyLink.HasOwnContact(applicant)) guardian = AdmissionSiblingFamilyLink.OwnGuardian(applicant);
		var cycle = await cycleRepository.FindAsync(application.AdmissionCycleId) ??
			throw new EntityNotFoundException(typeof(AdmissionCycle), application.AdmissionCycleId);
		var offering = await offeringRepository.FindAsync(application.AdmissionOfferingId) ??
			throw new EntityNotFoundException(typeof(AdmissionOffering), application.AdmissionOfferingId);
		var workflow = await workflowRepository.FindAsync(item => item.ApplicationId == id);
		return new FinalizationContext(application, applicant, guardian, cycle, offering, workflow);
	}

	private async Task<AdmissionApplicationDto> ChangeAsync(Guid id, AdmissionApplicationDecisionDto input, Action<AdmissionApplication> change, string? decision = null)
	{
		var application = await GetApplicationAsync(id);
		EnsureConcurrency(application, input.ConcurrencyStamp);
		if (decision is "approve" or "reject" or "waitlist")
		{
			var stage = await EnsureDecisionStageAsync(application);
			var policy = LazyServiceProvider.LazyGetRequiredService<AdmissionPrincipalDecisionPolicy>();
			if (await policy.RequiresPrincipalAsync(application.WorkflowDefinitionId))
			{
				var definition = await LazyServiceProvider.LazyGetRequiredService<IRepository<AdmissionWorkflowStageDefinition, Guid>>()
					.GetAsync(stage.DefinitionStageId);
				if (!definition.IsTerminalStage)
				{
					if (decision != "approve")
						throw new BusinessException(AdmissionErrorCodes.ApplicationDecisionInvalidState,
							"Save an admissions recommendation here. The Principal records the final decision.");
					application.RecordReviewRecommendation(stage.Id, input.Reason,
						CurrentUser.Id ?? throw new AbpAuthorizationException(), new DateTimeOffset(Clock.Now.ToUniversalTime()));
					await applicationRepository.UpdateAsync(application, false);
					await activityRepository.InsertAsync(LazyServiceProvider.LazyGetRequiredService<StudentJourneyAuditWriter>()
						.CreateActivity("AdmissionReviewRecommended", "Admissions recommendation saved", application.ApplicantId, application.Id), false);
					await CurrentUnitOfWork!.SaveChangesAsync();
					return AdmissionApplicationMapper.ToDto(application);
				}
				await policy.EnsurePrincipalAsync();
			}
		}
		change(application);
		if (decision == "reject")
			await LazyServiceProvider.LazyGetRequiredService<ShikshaMitra.Students.Records.StudentRecordAdmissionReturnClosureService>()
				.CloseRejectedApplicationAsync(application, input.Reason ?? string.Empty);
		await applicationRepository.UpdateAsync(application, false);
		await historyRepository.InsertAsync(new AdmissionApplicationDecisionHistory(GuidGenerator.Create(), CurrentTenant.Id,
			application.Id, application.Status, input.Reason, CurrentUser.Id), false);
		await activityRepository.InsertAsync(LazyServiceProvider.LazyGetRequiredService<StudentJourneyAuditWriter>().CreateActivity("ApplicationDecisionChanged", $"Application status changed to {application.Status}", application.ApplicantId, application.Id), false);
		await CurrentUnitOfWork!.SaveChangesAsync();
		var result = AdmissionApplicationMapper.ToDto(application);
		return result;
	}

	private async Task<AdmissionApplication> GetApplicationAsync(Guid id)
	{
		var application = await applicationRepository.FindAsync(id) ??
			throw new EntityNotFoundException(typeof(AdmissionApplication), id);
		await applicationScope.EnsureCanAccessAsync(application);
		return application;
	}

	private async Task EnsureOfferAvailableAsync(Guid id)
	{
		await GetApplicationAsync(id);
		if (AdmissionWorkflowStageTypeRegistry.Find(AdmissionWorkflowStageType.Offer)?.IsSelectable != true)
			throw new BusinessException(AdmissionOfferStageErrorCodes.InvalidState, "Offer actions are retired. Finalize the approved admission after completing its journey.");
	}

	private async Task EnsureFinalizationAuthorityAsync(AdmissionApplication application)
	{
		var policy = LazyServiceProvider.LazyGetRequiredService<AdmissionPrincipalDecisionPolicy>();
		if (await policy.RequiresPrincipalAsync(application.WorkflowDefinitionId)) await policy.EnsurePrincipalAsync();
	}

	private async Task<AdmissionApplicationStageInstance> EnsureDecisionStageAsync(AdmissionApplication application)
	{
		var workflow = await workflowRepository.FindAsync(item => item.ApplicationId == application.Id);
		var stage = application.CurrentStageInstanceId.HasValue ? await stageRepository.FindAsync(application.CurrentStageInstanceId.Value) : null;
		if (workflow?.Status != AdmissionWorkflowInstanceStatus.Active || stage?.WorkflowInstanceId != workflow.Id ||
			stage.Status != AdmissionRuntimeStageStatus.Active || stage.StageType != AdmissionWorkflowStageType.Approval)
			throw new BusinessException(AdmissionErrorCodes.ApplicationDecisionInvalidState,
				"Complete the preceding stages and open the active Admission decision stage before recording this decision.");
		return stage;
	}

	private static void EnsureConcurrency(AdmissionApplication application, string? stamp)
	{
		if (string.IsNullOrWhiteSpace(stamp) ||
		    !string.Equals(stamp, application.ConcurrencyStamp, StringComparison.Ordinal))
			throw new BusinessException(StudentOnboardingErrorCodes.ConcurrencyConflict);
	}

	private static AdmissionFinalizationResultDto BuildResult(
		AdmissionApplication application, Guid studentId, Guid caseId, bool reusedExistingStudent) => new()
	{
		Application = AdmissionApplicationMapper.ToDto(application),
		StudentId = studentId,
		OnboardingCaseId = caseId,
		ReusedExistingStudent = reusedExistingStudent
	};

	private sealed class StudentMatchRow
	{
		public bool Restricted { get; init; }
		public Guid Id { get; init; }
		public string? FirstName { get; init; }
		public string? MiddleName { get; init; }
		public string? LastName { get; init; }
		public DateTimeOffset? DateOfBirth { get; init; }
		public StudentLifeCycleStatusEnum Status { get; init; }
		public string? GrNumber { get; init; }
		public int? GrNo { get; init; }
		public Guid? AcademicYearId { get; init; }
	}

	private sealed record FinalizationContext(
		AdmissionApplication Application,
		AdmissionApplicant Applicant,
		AdmissionGuardian? Guardian,
		AdmissionCycle Cycle,
		AdmissionOffering Offering,
		AdmissionApplicationWorkflowInstance? Workflow);
}
