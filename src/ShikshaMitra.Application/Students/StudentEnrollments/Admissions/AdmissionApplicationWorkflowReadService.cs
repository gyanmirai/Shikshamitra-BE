using System;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp.Application.Services;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public class AdmissionApplicationWorkflowReadService(
	IRepository<AdmissionApplicationWorkflowInstance, Guid> workflowRepository,
	IRepository<AdmissionApplicationStageInstance, Guid> stageRepository,
	IRepository<AdmissionWorkflowStageDefinition, Guid> stageDefinitionRepository,
	IRepository<AdmissionWorkflowTransitionDefinition, Guid> transitionRepository,
	IRepository<AdmissionWorkflowTransitionHistory, Guid> historyRepository,
	AdmissionApplicationReadService applicationReadService)
	: ApplicationService, ITransientDependency
{
	public async Task<AdmissionApplicationWorkflowDto> GetAsync(Guid applicationId)
	{
		var application = await applicationReadService.GetEntityAsync(applicationId);
		var workflow = await GetInstanceAsync(applicationId);
		var stages = await stageRepository.GetListAsync(stage => stage.WorkflowInstanceId == workflow.Id);
		var definitions = await stageDefinitionRepository.GetListAsync(stage => stage.WorkflowDefinitionId == workflow.WorkflowDefinitionId);
		var current = stages.SingleOrDefault(stage => stage.Id == application.CurrentStageInstanceId);
		var requiresPrincipal = AdmissionPrincipalDecisionPolicy.RequiresPrincipal(definitions);
		var hasFinalDecision = application.Status is AdmissionApplicationStatus.Approved or AdmissionApplicationStatus.Rejected;
		var reviewDefinitions = definitions.Where(definition => requiresPrincipal &&
			definition.StageType == AdmissionWorkflowStageType.Approval && !definition.IsTerminalStage)
			.Select(definition => definition.Id).ToHashSet();
		var recommendations = stages.Where(stage => reviewDefinitions.Contains(stage.DefinitionStageId))
			.Select(stage => (stage.Id, Recommendation: application.GetReviewRecommendation(stage.Id)))
			.Where(item => item.Recommendation != null).ToDictionary(item => item.Id, item => item.Recommendation!);
		var canFinalizeAsPrincipal = requiresPrincipal && (workflow.Status == AdmissionWorkflowInstanceStatus.Completed ||
			current?.StageType == AdmissionWorkflowStageType.Approval && !reviewDefinitions.Contains(current.DefinitionStageId)) &&
			await LazyServiceProvider.LazyGetRequiredService<AdmissionPrincipalDecisionPolicy>().IsPrincipalAsync();
		var allTransitions = await transitionRepository.GetListAsync(item => item.WorkflowDefinitionId == workflow.WorkflowDefinitionId);
		var transitions = allTransitions.Where(transition => transition.FromStageId == current?.DefinitionStageId).ToList();
		var history = await historyRepository.GetListAsync(item => item.WorkflowInstanceId == workflow.Id);
		var actorNames = await LazyServiceProvider.LazyGetRequiredService<StudentJourneyActorReader>().ReadAsync(
			stages.Select(item => item.CompletedBy).Concat(history.Select(item => item.CreatorId))
				.Concat(recommendations.Values.Select(item => (Guid?)item.RecordedBy)));
		return new AdmissionApplicationWorkflowDto
		{
			WorkflowDefinitionId = application.WorkflowDefinitionId,
			Status = workflow.Status,
			StartedAt = AdmissionOfferUtcTime.Normalize(workflow.StartedAt),
			CompletedAt = NormalizeUtc(workflow.CompletedAt),
			CurrentStageInstanceId = application.CurrentStageInstanceId,
			PrincipalFinalizationRequired = requiresPrincipal,
			CanFinalizeAsPrincipal = canFinalizeAsPrincipal,
			NextRequiredAction = workflow.Status != AdmissionWorkflowInstanceStatus.Active || current == null
				? null : AdmissionWorkflowStageTypeRegistry.Find(current.StageType)?.NextRequiredAction,
			Stages = stages.OrderBy(stage => stage.DisplayOrder).Select(stage => new AdmissionApplicationStageDto
			{
				Id = stage.Id,
				DefinitionStageId = stage.DefinitionStageId,
				Code = stage.Code,
				Name = stage.Name,
				StageType = stage.StageType,
				DisplayOrder = stage.DisplayOrder,
				Status = stage.Status,
				IsTerminalStage = definitions.First(definition => definition.Id == stage.DefinitionStageId).IsTerminalStage,
				IsAdmissionsReview = reviewDefinitions.Contains(stage.DefinitionStageId),
				ReviewRecommendation = recommendations.TryGetValue(stage.Id, out var recommendation) ? new()
				{
					Note = recommendation.Note,
					RecordedBy = recommendation.RecordedBy,
					RecordedByName = StudentJourneyActorReader.Name(actorNames, recommendation.RecordedBy),
					RecordedAt = recommendation.RecordedAt
				} : null,
				AllowManualSkip = !(stage.StageType == AdmissionWorkflowStageType.Approval &&
					(requiresPrincipal || (!hasFinalDecision && definitions.First(definition => definition.Id == stage.DefinitionStageId).IsTerminalStage))) &&
					definitions.First(definition => definition.Id == stage.DefinitionStageId).AllowManualSkip,
				FormStageEnabled = stage.StageType == AdmissionWorkflowStageType.Form &&
					AdmissionFormStageAccessService.ReadPolicy(definitions.First(definition => definition.Id == stage.DefinitionStageId)) != null,
				PaymentStageEnabled = stage.StageType == AdmissionWorkflowStageType.Payment,
				OfferStageEnabled = false,
				SeatStageEnabled = stage.StageType == AdmissionWorkflowStageType.Seat &&
					AdmissionSeatAccessService.ReadPolicy(definitions.First(definition => definition.Id == stage.DefinitionStageId)) != null,
				AssessmentEnabled = stage.StageType == AdmissionWorkflowStageType.Assessment &&
					AdmissionAssessmentAccessService.ReadPolicy(definitions.First(definition => definition.Id == stage.DefinitionStageId)) != null,
				DocumentVerificationEnabled = stage.StageType == AdmissionWorkflowStageType.DocumentVerification &&
					AdmissionDocumentAccessService.ReadPolicy(definitions.First(definition => definition.Id == stage.DefinitionStageId)) != null,
				DocumentCollectionAvailable = workflow.Status == AdmissionWorkflowInstanceStatus.Active &&
					application.Status is AdmissionApplicationStatus.Draft or AdmissionApplicationStatus.Submitted &&
					current?.StageType == AdmissionWorkflowStageType.Form && current.Status == AdmissionRuntimeStageStatus.Active &&
					stage.StageType == AdmissionWorkflowStageType.DocumentVerification && stage.Status == AdmissionRuntimeStageStatus.Pending &&
					AdmissionDocumentAccessService.ReadPolicy(definitions.First(definition => definition.Id == stage.DefinitionStageId)) is { CollectionFormStageCode: not null } documentPolicy &&
					AdmissionDocumentCollectionRules.IsLinkedForm(definitions.First(item => item.Id == current.DefinitionStageId),
						definitions.First(item => item.Id == stage.DefinitionStageId), documentPolicy, allTransitions),
				EligibilityEnabled = false,
				ReviewEnabled = false,
				EnteredAt = NormalizeUtc(stage.EnteredAt),
				CompletedAt = NormalizeUtc(stage.CompletedAt),
				CompletedBy = stage.CompletedBy,
				CompletedByName = StudentJourneyActorReader.Name(actorNames, stage.CompletedBy),
				CompletionReason = stage.CompletionReason
			}).ToList(),
			AvailableTransitions = transitions.OrderBy(transition => transition.Priority).Select(transition =>
			{
				var target = stages.First(stage => stage.DefinitionStageId == transition.ToStageId);
				return new AdmissionWorkflowRuntimeTransitionDto
				{
					Id = transition.Id,
					ToStageDefinitionId = transition.ToStageId,
					ToStageInstanceId = target.Id,
					ToStageName = target.Name,
					Priority = transition.Priority,
					IsDefault = transition.IsDefault,
					ConditionRuleJson = transition.ConditionRuleJson
				};
			}).ToList(),
			History = history.OrderBy(item => item.OccurredAt).Select(item => new AdmissionWorkflowTransitionHistoryDto
			{
				Id = item.Id,
				ActorName = item.ExtraProperties.TryGetValue("ActorName", out var capturedName) && capturedName is string name && !string.IsNullOrWhiteSpace(name) ? name : StudentJourneyActorReader.Name(actorNames, item.CreatorId),
				FromStageInstanceId = item.FromStageInstanceId,
				ToStageInstanceId = item.ToStageInstanceId,
				TransitionDefinitionId = item.TransitionDefinitionId,
				Action = item.Action,
				Reason = item.Reason,
				ConditionEvaluationSnapshotJson = item.ConditionEvaluationSnapshotJson,
				OccurredAt = AdmissionOfferUtcTime.Normalize(item.OccurredAt)
			}).ToList()
		};
	}

	private static DateTime? NormalizeUtc(DateTime? value) => value.HasValue ? AdmissionOfferUtcTime.Normalize(value.Value) : null;

	public async Task<AdmissionApplicationWorkflowInstance> GetInstanceAsync(Guid applicationId) =>
		await workflowRepository.FindAsync(instance => instance.ApplicationId == applicationId) ??
		throw new EntityNotFoundException(typeof(AdmissionApplicationWorkflowInstance), applicationId);
}
