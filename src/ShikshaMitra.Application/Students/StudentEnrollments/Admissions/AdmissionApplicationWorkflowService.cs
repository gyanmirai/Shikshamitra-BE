using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public class AdmissionApplicationWorkflowService(
	IRepository<AdmissionApplication, Guid> applicationRepository,
	IRepository<AdmissionApplicationStageInstance, Guid> stageRepository,
	IRepository<AdmissionWorkflowStageDefinition, Guid> stageDefinitionRepository,
	IRepository<AdmissionWorkflowTransitionDefinition, Guid> transitionRepository,
	IRepository<AdmissionWorkflowTransitionHistory, Guid> historyRepository,
	IRepository<AdmissionApplicationWorkflowInstance, Guid> workflowRepository,
	IRepository<AdmissionActivity, Guid> activityRepository,
	AdmissionApplicationReadService applicationReadService,
	AdmissionApplicationWorkflowReadService workflowReadService,
	AdmissionWorkflowTransitionSelector transitionSelector,
	AdmissionWorkflowStageHandlerRegistry stageHandlerRegistry,
	AdmissionFeeSelectionAccessService feeSelection)
	: ApplicationService, ITransientDependency
{
	// Keep stage-specific graphs out of operations that do not use them.
	private AdmissionFormStageRuntimeService FormRuntime => LazyServiceProvider.LazyGetRequiredService<AdmissionFormStageRuntimeService>();
	private AdmissionInquiryRuntimeService InquiryRuntime => LazyServiceProvider.LazyGetRequiredService<AdmissionInquiryRuntimeService>();
	private AdmissionAssessmentRuntimeService AssessmentRuntime => LazyServiceProvider.LazyGetRequiredService<AdmissionAssessmentRuntimeService>();
	private AdmissionDocumentRuntimeService DocumentRuntime => LazyServiceProvider.LazyGetRequiredService<AdmissionDocumentRuntimeService>();
	private AdmissionEligibilityRuntimeService EligibilityRuntime => LazyServiceProvider.LazyGetRequiredService<AdmissionEligibilityRuntimeService>();
	private AdmissionReviewRuntimeService ReviewRuntime => LazyServiceProvider.LazyGetRequiredService<AdmissionReviewRuntimeService>();
	private AdmissionOfferRuntimeService OfferRuntime => LazyServiceProvider.LazyGetRequiredService<AdmissionOfferRuntimeService>();
	private AdmissionSeatRuntimeService SeatRuntime => LazyServiceProvider.LazyGetRequiredService<AdmissionSeatRuntimeService>();
	private AdmissionWorkflowRuntimeValueService RuntimeValues => LazyServiceProvider.LazyGetRequiredService<AdmissionWorkflowRuntimeValueService>();

	public async Task<AdmissionApplicationWorkflowDto> AdvanceAsync(Guid id, AdvanceAdmissionWorkflowDto input)
	{
		var application = await applicationReadService.GetEntityAsync(id);
		if (string.IsNullOrWhiteSpace(input.IdempotencyKey))
			throw new BusinessException(AdmissionApplicationErrorCodes.IdempotencyKeyRequired);
		var workflow = await workflowReadService.GetInstanceAsync(id);
		var existing = await historyRepository.FindAsync(history =>
			history.WorkflowInstanceId == workflow.Id && history.IdempotencyKey == input.IdempotencyKey.Trim());
		if (existing != null) return await workflowReadService.GetAsync(id);
		if (string.IsNullOrWhiteSpace(input.ConcurrencyStamp) ||
			!string.Equals(input.ConcurrencyStamp, application.ConcurrencyStamp, StringComparison.Ordinal))
			throw new BusinessException(AdmissionApplicationErrorCodes.ConcurrencyConflict);
		await AdvanceInternalAsync(application, workflow, input);
		await CurrentUnitOfWork!.SaveChangesAsync();
		return await workflowReadService.GetAsync(id);
	}

	public async Task AdvanceAfterSubmitAsync(AdmissionApplication application)
	{
		var workflow = await workflowRepository.FindAsync(instance => instance.ApplicationId == application.Id);
		if (workflow == null) return;

		// Current workflows start at Form, while older published workflows can still
		// contain Inquiry -> Form. A form submission must consume both legacy handoff
		// stages in one idempotent operation, then stop before the first operational
		// stage (assessment, documents, review, and so on).
		while (application.CurrentStageInstanceId is Guid currentStageId)
		{
			var current = await stageRepository.GetAsync(currentStageId);
			if (current.StageType is not (AdmissionWorkflowStageType.Inquiry or AdmissionWorkflowStageType.Form))
				return;
			if (current.StageType == AdmissionWorkflowStageType.Form &&
				AdmissionFormStageAccessService.ReadPolicy(await stageDefinitionRepository.GetAsync(current.DefinitionStageId)) != null &&
				!await FormRuntime.ShouldAdvanceAfterSubmitAsync(application.Id)) return;

			await AdvanceInternalAsync(application, workflow, new AdvanceAdmissionWorkflowDto
			{
				ExpectedCurrentStageInstanceId = currentStageId,
				IdempotencyKey = $"submit:{application.Id:N}:{currentStageId:N}"
			});

			if (workflow.Status != AdmissionWorkflowInstanceStatus.Active) return;
		}
	}

	private async Task AdvanceInternalAsync(
		AdmissionApplication application,
		AdmissionApplicationWorkflowInstance workflow,
		AdvanceAdmissionWorkflowDto input)
	{
		if (workflow.Status != AdmissionWorkflowInstanceStatus.Active)
			throw new BusinessException(AdmissionApplicationErrorCodes.WorkflowAlreadyCompleted);
		if (application.CurrentStageInstanceId != input.ExpectedCurrentStageInstanceId)
			throw new BusinessException(AdmissionApplicationErrorCodes.InvalidCurrentStage);
		var stages = await stageRepository.GetListAsync(stage => stage.WorkflowInstanceId == workflow.Id);
		var current = stages.SingleOrDefault(stage => stage.Id == application.CurrentStageInstanceId) ??
			throw new BusinessException(AdmissionApplicationErrorCodes.InvalidCurrentStage);
		var definition = await stageDefinitionRepository.FindAsync(current.DefinitionStageId) ??
			throw new EntityNotFoundException(typeof(AdmissionWorkflowStageDefinition), current.DefinitionStageId);
		var isTerminalApproval = current.StageType == AdmissionWorkflowStageType.Approval && definition.IsTerminalStage;
		var isAdmissionsReview = false;
		if (current.StageType == AdmissionWorkflowStageType.Approval)
		{
			var policy = LazyServiceProvider.LazyGetRequiredService<AdmissionPrincipalDecisionPolicy>();
			if (await policy.RequiresPrincipalAsync(workflow.WorkflowDefinitionId))
			{
				if (input.SkipCurrentStage || input.AdminOverride)
					throw new BusinessException(AdmissionApplicationErrorCodes.ManualSkipNotAllowed);
				isAdmissionsReview = !definition.IsTerminalStage;
				if (isAdmissionsReview && application.GetReviewRecommendation(current.Id) == null)
					throw new BusinessException(AdmissionApplicationErrorCodes.StageCannotAdvance,
						"Save the admissions recommendation before continuing.");
				if (definition.IsTerminalStage)
				{
					await policy.EnsurePrincipalAsync();
					if (stages.Any(stage => stage.StageType == AdmissionWorkflowStageType.Approval &&
						stage.DisplayOrder < current.DisplayOrder && stage.Status != AdmissionRuntimeStageStatus.Completed))
						throw new BusinessException(AdmissionApplicationErrorCodes.StageCannotAdvance,
							"Complete the admissions review before finalizing admission.");
				}
			}
		}
		if (current.StageType is AdmissionWorkflowStageType.Eligibility or AdmissionWorkflowStageType.Review or AdmissionWorkflowStageType.Offer)
			throw new BusinessException(AdmissionApplicationErrorCodes.StageCannotAdvance, "This stage type is retired. Configure a journey using the five supported stage types.");
		if (input.DeferFeeCollection && (current.StageType != AdmissionWorkflowStageType.Payment || input.SkipCurrentStage || input.AdminOverride))
			throw new BusinessException(AdmissionFeeSelectionErrorCodes.InvalidState,
				"Collect later is available only in the Payment stage and cannot override workflow routing.");
		if (input.DeferFeeCollection && (string.IsNullOrWhiteSpace(input.Reason) || input.Reason.Trim().Length > 512))
			throw new BusinessException(AdmissionFeeSelectionErrorCodes.DeferralReasonRequired,
				"Enter a reason of up to 512 characters for collecting fees later in Onboarding.");
		if (input.SkipCurrentStage && definition.IsRequired && !input.AdminOverride)
			throw new BusinessException(AdmissionApplicationErrorCodes.ManualSkipNotAllowed)
				.WithData("Reason", "Required stages can only be bypassed through the emergency override.");
		var managedForm = current.StageType == AdmissionWorkflowStageType.Form && AdmissionFormStageAccessService.ReadPolicy(definition) != null;
		var managedInquiry = current.StageType == AdmissionWorkflowStageType.Inquiry && AdmissionInquiryPolicyResolver.Read(definition) != null;
		if (managedInquiry && input.SkipCurrentStage) throw new BusinessException(AdmissionApplicationErrorCodes.ManualSkipNotAllowed);
		var inquiry = managedInquiry ? await InquiryRuntime.EnsureStageCompleteAsync(application, definition) : null;
		var managedAssessment = current.StageType == AdmissionWorkflowStageType.Assessment && AdmissionAssessmentAccessService.ReadPolicy(definition) != null;
		if (input.SkipCurrentStage && !input.AdminOverride && (managedForm || managedAssessment))
			throw new BusinessException(AdmissionApplicationErrorCodes.ManualSkipNotAllowed,
				"Complete the stage requirements before continuing.");
		if (managedAssessment) await AssessmentRuntime.EnsureAccessAsync(application.Id, current.Id);
		var managedDocuments = current.StageType == AdmissionWorkflowStageType.DocumentVerification && AdmissionDocumentAccessService.ReadPolicy(definition) != null;
		AdmissionDocumentEvaluation? documents = managedDocuments ? await DocumentRuntime.EnsureCompleteAsync(application.Id, current.Id) : null;
		var managedEligibility = current.StageType == AdmissionWorkflowStageType.Eligibility && AdmissionEligibilityAccessService.ReadPolicy(definition) != null;
		var eligibility = managedEligibility ? await EligibilityRuntime.EnsureEvidenceAsync(application.Id, current.Id) : null;
		var managedReview = current.StageType == AdmissionWorkflowStageType.Review && AdmissionReviewAccessService.ReadPolicy(definition) != null;
		if (managedReview && input.SkipCurrentStage) throw new BusinessException(AdmissionApplicationErrorCodes.ManualSkipNotAllowed);
		var review = managedReview ? await ReviewRuntime.EnsureCompleteAsync(application.Id, current.Id) : null;
		var managedPayment = current.StageType == AdmissionWorkflowStageType.Payment;
		if (managedPayment && input.SkipCurrentStage) throw new BusinessException(AdmissionApplicationErrorCodes.ManualSkipNotAllowed);
		if (managedPayment && !input.DeferFeeCollection)
		{
			var selectionContext = await feeSelection.GetContextAsync(application);
			var completion = await LazyServiceProvider.LazyGetRequiredService<AdmissionPaymentCompletionReader>()
				.ReadAsync(application, current, true, selectionContext.Owner?.Id);
			if (!completion.CanComplete)
				throw new BusinessException(AdmissionFeeSelectionErrorCodes.CollectionOrDeferralRequired,
					completion.Blocker ?? "Record a confirmed payment or collect later in Onboarding with a reason.");
			await feeSelection.EnsureSelectionAsync(application);
		}
		AdmissionPaymentStageDto? payment = null;
		var managedOffer = current.StageType == AdmissionWorkflowStageType.Offer && AdmissionOfferAccessService.ReadPolicy(definition) != null;
		if (managedOffer && input.SkipCurrentStage) throw new BusinessException(AdmissionApplicationErrorCodes.ManualSkipNotAllowed);
		var offer = managedOffer ? await OfferRuntime.EnsureCompleteAsync(application.Id, current.Id) : null;
		var managedSeat = current.StageType == AdmissionWorkflowStageType.Seat && AdmissionSeatAccessService.ReadPolicy(definition) != null;
		if (managedSeat && input.SkipCurrentStage) throw new BusinessException(AdmissionApplicationErrorCodes.ManualSkipNotAllowed);
		var seat = managedSeat ? await SeatRuntime.EnsureCompleteAsync(application.Id, current.Id) : null;
		if (input.SkipCurrentStage && !input.AdminOverride && !definition.AllowManualSkip)
			throw new BusinessException(AdmissionApplicationErrorCodes.ManualSkipNotAllowed);
		var context = new AdmissionWorkflowStageRuntimeContext(
			application.Id, workflow.Id, current.Id, application.Status);
		// A final admission decision is mandatory even when a privileged actor overrides routing.
		if (isTerminalApproval || (!input.SkipCurrentStage && !input.AdminOverride && !isAdmissionsReview && !managedReview && !managedInquiry && !managedPayment && !managedOffer && !managedSeat))
			await stageHandlerRegistry.EnsureCanCompleteAsync(current.StageType, context);
		AdmissionAssessmentAttempt? assessment = null;
		if (!input.SkipCurrentStage && !input.AdminOverride && managedAssessment)
			assessment = await AssessmentRuntime.EnsureCompleteAsync(application.Id, current.Id);
		if (!input.SkipCurrentStage && !input.AdminOverride && managedForm)
			await FormRuntime.EnsureCompleteAsync(application.Id, current.Id);

		// Approval has no assessed evidence or outgoing route when terminal. Preserve
		// the completion guards, hooks and audit above/below without loading unused facts.
		if (isTerminalApproval)
		{
			await CompleteCurrentAsync(application, workflow, current, input, context);
			await EnterNextAsync(application, workflow, current, null, null);
			await RecordHistoryAsync(application, workflow, current, null, null, input);
			return;
		}

		var transitions = await transitionRepository.GetListAsync(transition =>
			transition.WorkflowDefinitionId == application.WorkflowDefinitionId &&
			transition.FromStageId == current.DefinitionStageId);
		var runtimeValues = await RuntimeValues.ReadAsync(application, managedAssessment ? current.Id : null, managedInquiry || managedDocuments || managedEligibility || managedReview);
		runtimeValues = await InquiryRuntime.AddFactsAsync(application, runtimeValues, inquiry);
		runtimeValues = await DocumentRuntime.AddFactsAsync(application, runtimeValues, documents);
		runtimeValues = await EligibilityRuntime.AddFactsAsync(application, runtimeValues, eligibility);
		runtimeValues = await ReviewRuntime.AddFactsAsync(application, runtimeValues, review);
		runtimeValues = AdmissionPaymentRuntimeService.AddFacts(runtimeValues, payment);
		if (managedPayment)
			runtimeValues = new Dictionary<string, string>(runtimeValues, StringComparer.OrdinalIgnoreCase)
			{ ["payment.status"] = input.DeferFeeCollection ? "collectionDeferred" : "collectionRecorded" };
		runtimeValues = AdmissionOfferRuntimeService.AddFacts(runtimeValues, offer);
		runtimeValues = AdmissionSeatRuntimeService.AddFacts(runtimeValues, seat);
		var selected = definition.IsTerminalStage ? null : transitionSelector.Select(
			transitions, runtimeValues, input.TransitionDefinitionId, input.AdminOverride);
		if (assessment != null) AdmissionAssessmentEvidence.EnsureRoute(assessment, selected, runtimeValues);
		if (eligibility != null) AdmissionEligibilityEvidence.EnsureRoute(eligibility.Status, selected, runtimeValues);
		if (review != null) AdmissionReviewRouteRules.EnsureRoute(review.Decision!.Decision, selected, runtimeValues);
		if (offer != null) AdmissionOfferRouteRules.EnsureRoute(offer.Status, selected, runtimeValues);
		if (seat != null) AdmissionSeatRouteRules.EnsureRoute(seat.Status, selected, runtimeValues);
		var next = selected == null ? null : stages.SingleOrDefault(stage =>
			stage.DefinitionStageId == selected.ToStageId && stage.Status == AdmissionRuntimeStageStatus.Pending) ??
			throw new BusinessException(AdmissionApplicationErrorCodes.NoEligibleTransition);
		if (input.DeferFeeCollection)
		{
			application.DeferFeeCollection(current.Id, input.Reason!, CurrentUser.Id ?? throw new Volo.Abp.Authorization.AbpAuthorizationException(),
				new DateTimeOffset(Clock.Now.ToUniversalTime()));
			input.Reason = application.GetFeeCollectionDeferral()!.Reason;
		}
		await CompleteCurrentAsync(application, workflow, current, input, context);
		await EnterNextAsync(application, workflow, current, next, selected);
		await RecordHistoryAsync(application, workflow, current, next, selected, input,
			!managedPayment && inquiry == null && assessment == null && documents == null && eligibility == null && review == null && payment == null && offer == null && seat == null ? null : runtimeValues);
	}

	private async Task CompleteCurrentAsync(
		AdmissionApplication application,
		AdmissionApplicationWorkflowInstance workflow,
		AdmissionApplicationStageInstance current,
		AdvanceAdmissionWorkflowDto input,
		AdmissionWorkflowStageRuntimeContext context)
	{
		if (input.SkipCurrentStage)
		{
			current.Skip(CurrentUser.Id, input.Reason!);
			application.RecordStageSkipped(workflow.Id, current.Id, input.Reason!);
		}
		else
		{
			current.Complete(CurrentUser.Id, input.Reason);
			if (!input.AdminOverride) await stageHandlerRegistry.OnCompleteAsync(current.StageType, context);
			application.RecordStageCompleted(workflow.Id, current.Id);
		}
		await stageRepository.UpdateAsync(current, false);
	}

	private async Task EnterNextAsync(
		AdmissionApplication application,
		AdmissionApplicationWorkflowInstance workflow,
		AdmissionApplicationStageInstance current,
		AdmissionApplicationStageInstance? next,
		AdmissionWorkflowTransitionDefinition? selected)
	{
		if (next == null)
		{
			workflow.Complete();
			application.CompleteWorkflow();
			application.RecordWorkflowCompleted(workflow.Id, current.Id);
			await workflowRepository.UpdateAsync(workflow, false);
			return;
		}
		next.Enter();
		await stageHandlerRegistry.OnEnterAsync(next.StageType,
			new AdmissionWorkflowStageRuntimeContext(application.Id, workflow.Id, next.Id, application.Status));
		application.SetCurrentStage(next.Id);
		await ReviewRuntime.EnterAsync(application, next);
		await SeatRuntime.EnterAsync(application, next);
		application.RecordTransitioned(workflow.Id, current.Id, next.Id, selected?.Id);
		application.RecordStageEntered(workflow.Id, next.Id);
		await stageRepository.UpdateAsync(next, false);
	}

	private async Task RecordHistoryAsync(
		AdmissionApplication application,
		AdmissionApplicationWorkflowInstance workflow,
		AdmissionApplicationStageInstance current,
		AdmissionApplicationStageInstance? next,
		AdmissionWorkflowTransitionDefinition? selected,
		AdvanceAdmissionWorkflowDto input,
		IReadOnlyDictionary<string, string>? assessedValues = null)
	{
		await historyRepository.InsertAsync(LazyServiceProvider.LazyGetRequiredService<StudentJourneyAuditWriter>().CreateTransition(application.Id, workflow.Id, current.Id, next?.Id,
			selected?.Id, GetAction(input), input.IdempotencyKey.Trim(), input.Reason,
			JsonSerializer.Serialize(new { selected?.Id, selected?.IsDefault, selected?.ConditionRuleJson, AssessedValues = assessedValues })), false);
		await applicationRepository.UpdateAsync(application, false);
		await AddActivitiesAsync(application, current, next, input);
	}

	private async Task AddActivitiesAsync(
		AdmissionApplication application,
		AdmissionApplicationStageInstance current,
		AdmissionApplicationStageInstance? next,
		AdvanceAdmissionWorkflowDto input)
	{
		await activityRepository.InsertAsync(LazyServiceProvider.LazyGetRequiredService<StudentJourneyAuditWriter>().CreateActivity(input.SkipCurrentStage ? "WorkflowStageSkipped" : "WorkflowStageCompleted",
			input.SkipCurrentStage ? $"Stage skipped: {current.Name}" : $"Stage completed: {current.Name}",
			application.ApplicantId, application.Id,
			metadataJson: JsonSerializer.Serialize(new { current.Id, NextStageInstanceId = next?.Id, input.Reason })), false);
		if (input.DeferFeeCollection)
			await activityRepository.InsertAsync(LazyServiceProvider.LazyGetRequiredService<StudentJourneyAuditWriter>().CreateActivity("FeeCollectionDeferred", "Fee collection deferred to Onboarding.", application.ApplicantId, application.Id,
				metadataJson: JsonSerializer.Serialize(application.GetFeeCollectionDeferral())), false);
		var eventType = next == null ? "WorkflowCompleted" : "WorkflowTransitioned";
		var description = next == null ? $"Workflow completed at {current.Name}" : $"Workflow moved from {current.Name} to {next.Name}";
		await activityRepository.InsertAsync(LazyServiceProvider.LazyGetRequiredService<StudentJourneyAuditWriter>().CreateActivity(eventType, description, application.ApplicantId, application.Id), false);
		if (next != null)
			await activityRepository.InsertAsync(LazyServiceProvider.LazyGetRequiredService<StudentJourneyAuditWriter>().CreateActivity("WorkflowStageEntered", $"Stage entered: {next.Name}", application.ApplicantId, application.Id), false);
	}

	private static AdmissionWorkflowTransitionAction GetAction(AdvanceAdmissionWorkflowDto input) =>
		input.AdminOverride ? AdmissionWorkflowTransitionAction.AdminOverride :
		input.SkipCurrentStage ? AdmissionWorkflowTransitionAction.Skipped :
		AdmissionWorkflowTransitionAction.Completed;
}
