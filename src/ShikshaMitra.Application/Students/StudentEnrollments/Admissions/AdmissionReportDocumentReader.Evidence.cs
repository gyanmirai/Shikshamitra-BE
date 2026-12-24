using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Students.StudentEnrollments.Settings;
using Volo.Abp;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public partial class AdmissionReportDocumentReader
{
	private static readonly Dictionary<string, string> NoConditionalFacts = new(StringComparer.OrdinalIgnoreCase);

	private async Task<List<PolicyRow>> GetAdmissionPoliciesAsync(List<AdmissionPolicyCandidate> candidates)
	{
		var pending = candidates.Where(row => !row.HasHistory && row.FormDefinitionId.HasValue &&
			AdmissionStagePreparationRules.CanPrepare(row.Application, row.WorkflowStatus, row.StageStatus)).ToList();
		var formIds = pending.Select(row => row.FormDefinitionId!.Value).Distinct().ToArray();
		var workflowIds = pending.Select(row => row.Application.WorkflowDefinitionId).Distinct().ToArray();
		var forms = formIds.Length == 0 ? new Dictionary<Guid, AdmissionWorkflowStageDefinition>() :
			(await definitions.GetListAsync(form => Enumerable.Contains(formIds, form.Id))).ToDictionary(form => form.Id);
		var routes = (workflowIds.Length == 0 ? [] : await transitions.GetListAsync(route =>
			Enumerable.Contains(workflowIds, route.WorkflowDefinitionId))).ToLookup(route => route.WorkflowDefinitionId);

		var result = new List<PolicyRow>();
		foreach (var row in candidates.Where(row => row.HasHistory).Concat(pending))
		{
			var policy = ReadPublishedPolicy(row.Definition);
			if (policy == null) continue;
			if (!row.HasHistory)
			{
				var form = forms.GetValueOrDefault(row.FormDefinitionId!.Value);
				// Current policies allow preparing a pending stage without a saved Form code.
				// Use the active Form when following those routes and honor saved historical codes.
				if (form == null || !AdmissionDocumentCollectionRules.IsLinkedForm(form, row.Definition,
					policy with { CollectionFormStageCode = policy.CollectionFormStageCode ?? form.Code },
					routes[row.Application.WorkflowDefinitionId].ToList())) continue;
			}
			result.Add(new PolicyRow(row.Application.Id, row.Application, row.Name, row.StandardId, row.StageId, policy));
		}
		return result;
	}

	private static AdmissionDocumentPolicy? ReadPublishedPolicy(AdmissionWorkflowStageDefinition definition)
	{
		try
		{
			// Keep published historical collection modes, conditions and waiver rules, just as Setup does
			// when freezing its checklist. Normalization can supply codes to older draft-shaped settings.
			return AdmissionDocumentPolicy.Read(definition.ConfigurationJson);
		}
		catch (ArgumentException)
		{
			return AdmissionDocumentAccessService.ReadPolicy(definition);
		}
	}

	private async Task<List<PolicyRow>> GetPinnedSetupPoliciesAsync(List<PolicyRow> policies)
	{
		if (policies.Count == 0) return policies;
		var tenantId = CurrentTenant.Id;
		var stageIds = policies.Select(row => row.StageId).Distinct().ToArray();
		var stageRows = (await stages.GetQueryableAsync()).Where(stage => stage.TenantId == tenantId &&
			stage.StageType == AdmissionWorkflowStageType.DocumentVerification && Enumerable.Contains(stageIds, stage.Id));
		var workflowRows = (await workflows.GetQueryableAsync()).Where(workflow => workflow.TenantId == tenantId);
		var definitionRows = await definitions.GetQueryableAsync();
		var valid = (await AsyncExecuter.ToListAsync(
			from stage in stageRows
			join workflow in workflowRows on stage.WorkflowInstanceId equals workflow.Id
			join definition in definitionRows on stage.DefinitionStageId equals definition.Id
			where definition.WorkflowDefinitionId == workflow.WorkflowDefinitionId &&
				definition.StageType == AdmissionWorkflowStageType.DocumentVerification
			select new { StageId = stage.Id, workflow.ApplicationId, workflow.WorkflowDefinitionId }))
			.ToDictionary(row => row.StageId);
		return policies.Where(row => valid.TryGetValue(row.StageId, out var found) &&
			found.ApplicationId == row.Application.Id && found.WorkflowDefinitionId == row.Application.WorkflowDefinitionId).ToList();
	}

	private async Task<List<DocumentRow>> EvaluateAsync(List<PolicyRow> policies, string section)
	{
		if (policies.Count == 0) return [];
		var tenantId = CurrentTenant.Id;
		var stageIds = policies.Select(row => row.StageId).Distinct().ToArray();
		var applicationIds = policies.Select(row => row.Application.Id).Distinct().ToArray();
		var versions = (await evidence.GetListAsync(item => item.TenantId == tenantId &&
			Enumerable.Contains(stageIds, item.StageInstanceId) && Enumerable.Contains(applicationIds, item.ApplicationId)))
			.ToLookup(item => (item.ApplicationId, item.StageInstanceId));
		var decisions = (await reviews.GetListAsync(item => item.TenantId == tenantId &&
			Enumerable.Contains(stageIds, item.StageInstanceId) && Enumerable.Contains(applicationIds, item.ApplicationId)))
			.ToLookup(item => (item.ApplicationId, item.StageInstanceId));
		var conditionalApplications = policies.Where(row => row.Policy.Requirements.Any(requirement => requirement.Requirement == "conditional"))
			.Select(row => row.Application).DistinctBy(application => application.Id).ToList();
		var facts = await runtimeValues.ReadDocumentBatchAsync(conditionalApplications);

		var result = new List<DocumentRow>();
		foreach (var row in policies)
		{
			var key = (row.Application.Id, row.StageId);
			var evidenceRows = versions[key].ToList();
			var reviewRows = decisions[key].ToList();
			var values = facts.GetValueOrDefault(row.Application.Id) ?? NoConditionalFacts;
			foreach (var requirement in row.Policy.Requirements)
			{
				var item = AdmissionDocumentEvaluationService.Evaluate(requirement, row.Policy, values, evidenceRows, reviewRows, row.StandardId);
				if (item.ConditionStatus == "notMatched") continue;
				var latest = item.Latest;
				var lastReview = item.Reviews.Where(review => review.EvidenceId == latest?.Id)
					.Select(review => (DateTime?)review.ReviewedAt).Max();
				var status = item.Status == "rejected" ? "replacementRequested" : item.Status;
				var lastAction = Later(lastReview, latest?.SubmittedAt);
				var personId = section == "Student Setup" ? row.Application.StudentId ?? row.Application.ApplicantId : row.Application.ApplicantId;
				result.Add(new DocumentRow(row.CaseId, personId, row.Name, row.Application.ApplicationNumber, section,
					requirement.Name, requirement.Code, requirement.DocumentTypeId, item.IsRequired, status, lastAction, item.Blockers.Count == 0));
			}
		}
		return result;
	}

	private async Task<IEnumerable<DocumentRow>> ReadLegacySetupAsync(List<SetupRow> cases,
		List<DocumentType> types, IQueryable<AdmissionApplication> applications)
	{
		if (types.Count == 0) return [];
		var tenantId = CurrentTenant.Id;
		var studentIds = cases.Select(row => row.Case.StudentId).Distinct().ToArray();
		var uploads = (await studentDocuments.GetListAsync(item => item.TenantId == tenantId &&
			Enumerable.Contains(studentIds, item.StudentId))).GroupBy(item => (item.StudentId, item.DocumentTypeId))
			.ToDictionary(group => group.Key, group => group.OrderByDescending(item => item.CreationTime).ThenBy(item => item.Id).First());
		var accepted = await studentEvidence.ReadAcceptedUploadDatesAsync(studentIds, applications);
		return from row in cases
			from type in types
			let key = (row.Case.StudentId, type.Id)
			let upload = uploads.GetValueOrDefault(key)
			let verified = accepted.TryGetValue(key, out var checkedAt) ? checkedAt : (DateTime?)null
			let satisfied = verified.HasValue || upload?.ValidatedAt.HasValue == true
			let action = Later(verified, upload?.ValidatedAt?.UtcDateTime ?? upload?.CreationTime)
			let status = satisfied ? "accepted" : upload == null ? "missing" : "pendingReview"
			select new DocumentRow(row.Case.Id, row.Case.StudentId, row.Name, row.Application.ApplicationNumber, "Student Setup", type.Name,
				type.Id.ToString("D"), type.Id, type.IsRequired, status, action, satisfied);
	}

	private static DateTime? Later(DateTime? first, DateTime? second) =>
		first.HasValue && (!second.HasValue || first.Value > second.Value) ? first : second;
}
