using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Data;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

[RemoteService(false)]
public class AdmissionVersionDeploymentService(
	IRepository<AdmissionOffering, Guid> offerings,
	IRepository<AdmissionCycle, Guid> cycles,
	IRepository<AdmissionFormDefinition, Guid> forms,
	IRepository<AdmissionWorkflowDefinition, Guid> workflows,
	AdmissionOfferingWorkflowConfigurationResolver resolver,
	AdmissionOfferingConfigurationValidator validator,
	AdmissionPublicationPopulationReader population,
	IAdmissionOfferingConfigurationLock intakeLock) : ApplicationService, ITransientDependency
{
	// Creation/reconfiguration and version publication must agree on the same complete offering set.
	internal const string OfferingSetLock = "/offering-version-deployment/";
	internal const string NewerFormPublished = "A newer form version is already published. Start from its current version.";
	internal const string NewerWorkflowPublished = "A newer stage version is already published. Start from its current version.";
	internal Task LockAsync() => LazyServiceProvider.LazyGetRequiredService<IAdmissionWorkflowPublicationLock>()
		.AcquireAsync(CurrentTenant.Id, OfferingSetLock);

	internal async Task EnsureNoDeletedFormsAsync(IEnumerable<Guid> references)
	{
		var ids = references.Distinct().ToArray();
		if (ids.Length == 0) return;
		using var includeDeleted = LazyServiceProvider.LazyGetRequiredService<IDataFilter>().Disable<ISoftDelete>();
		if (await forms.AnyAsync(row => row.TenantId == CurrentTenant.Id && row.IsDeleted && Enumerable.Contains(ids, row.Id)))
			throw new BusinessException(AdmissionErrorCodes.SettingReferenceDeleted,
				"A selected form was deleted. Reload and choose an available form.");
	}

	internal async Task<bool> HasLinkedFormsAsync(AdmissionFormDefinition form)
	{
		var family = (await forms.GetQueryableAsync()).Where(row => row.TenantId == CurrentTenant.Id && row.Code == form.Code && row.Purpose == form.Purpose);
		return await AsyncExecuter.AnyAsync((await offerings.GetQueryableAsync()).Where(offering => offering.TenantId == CurrentTenant.Id &&
			family.Any(version => version.Id == offering.ApplicationFormDefinitionId || version.Id == offering.InquiryFormDefinitionId)));
	}

	internal async Task<bool> HasLinkedWorkflowsAsync(AdmissionWorkflowDefinition workflow)
	{
		var family = (await workflows.GetQueryableAsync()).Where(row => row.TenantId == CurrentTenant.Id && row.Code == workflow.Code);
		return await AsyncExecuter.AnyAsync((await offerings.GetQueryableAsync()).Where(offering => offering.TenantId == CurrentTenant.Id &&
			family.Any(version => version.Id == offering.WorkflowDefinitionId)));
	}

	internal async Task<AdmissionPublicationImpactDto> FormAsync(AdmissionFormDefinition draft, ApplyAdmissionVersionDto? request = null)
	{
		var family = await forms.GetListAsync(form => form.TenantId == CurrentTenant.Id && form.Code == draft.Code && form.Purpose == draft.Purpose);
		var reader = LazyServiceProvider.LazyGetRequiredService<AdmissionFormInheritanceService>();
		var previous = family.Where(form => form.Version < draft.Version && form.Status == AdmissionFormStatus.Published)
			.OrderByDescending(form => form.Version).FirstOrDefault()?.Id ?? draft.ParentVersionId;
		var result = NewImpact(draft.Id, previous, draft.Version, draft.ConcurrencyStamp);
		if (previous is Guid parentId)
			result.Changes.AddRange(AdmissionPublicationDiff.Form(await reader.ReadDefinitionAsync(parentId), await reader.ReadDefinitionAsync(draft.Id)));
		if (family.Any(form => form.Version > draft.Version && form.Status == AdmissionFormStatus.Published))
			result.BlockingReasons.Add(NewerFormPublished);
		if (draft.Status != AdmissionFormStatus.Draft) result.BlockingReasons.Add("Only a saved draft can be applied.");
		return await BuildAsync(result, family.ToDictionary(form => form.Id, form => form.Version), draft.Purpose, request);
	}

	internal async Task<AdmissionPublicationImpactDto> WorkflowAsync(AdmissionWorkflowDefinition draft, ApplyAdmissionVersionDto? request = null)
	{
		var family = await workflows.GetListAsync(flow => flow.TenantId == CurrentTenant.Id && flow.Code == draft.Code);
		var previous = family.Where(flow => flow.Version < draft.Version && flow.Status == AdmissionWorkflowStatus.Published)
			.OrderByDescending(flow => flow.Version).FirstOrDefault()?.Id ?? draft.ParentVersionId;
		var result = NewImpact(draft.Id, previous, draft.Version, draft.ConcurrencyStamp);
		if (previous is Guid parentId)
		{
			var store = LazyServiceProvider.LazyGetRequiredService<AdmissionWorkflowDefinitionStore>();
			async Task<JsonElement> Definition(AdmissionWorkflowDefinition flow) =>
				AdmissionWorkflowVersionComparer.ToDefinition(flow, await store.GetStagesAsync(flow.Id), await store.GetTransitionsAsync(flow.Id));
			result.Changes.AddRange(AdmissionPublicationDiff.Workflow(await Definition(await workflows.GetAsync(parentId)), await Definition(draft)));
		}
		if (family.Any(flow => flow.Version > draft.Version && flow.Status == AdmissionWorkflowStatus.Published))
			result.BlockingReasons.Add(NewerWorkflowPublished);
		if (draft.Status is not (AdmissionWorkflowStatus.Draft or AdmissionWorkflowStatus.Validated or AdmissionWorkflowStatus.Approved or AdmissionWorkflowStatus.Scheduled))
			result.BlockingReasons.Add("This stage version is not ready for publication.");
		return await BuildAsync(result, family.ToDictionary(flow => flow.Id, flow => flow.Version), null, request);
	}

	private static AdmissionPublicationImpactDto NewImpact(Guid id, Guid? parentId, int version, string stamp) =>
		new() { DraftId = id, PreviousVersionId = parentId, Version = version, ConcurrencyStamp = stamp };

	private async Task<AdmissionPublicationImpactDto> BuildAsync(AdmissionPublicationImpactDto result,
		Dictionary<Guid, int> versions, AdmissionFormPurpose? purpose, ApplyAdmissionVersionDto? request)
	{
		if (!result.PreviousVersionId.HasValue || result.Changes.Count == 0)
			result.BlockingReasons.Add("Save a change to a new version before applying it.");
		var ids = versions.Keys.ToArray();
		var candidates = (await offerings.GetQueryableAsync()).Where(row => row.TenantId == CurrentTenant.Id);
		candidates = purpose switch
		{
			AdmissionFormPurpose.Inquiry => candidates.Where(row => row.InquiryFormDefinitionId.HasValue && Enumerable.Contains(ids, row.InquiryFormDefinitionId.Value)),
			AdmissionFormPurpose.Registration => candidates.Where(row => row.ApplicationFormDefinitionId.HasValue && Enumerable.Contains(ids, row.ApplicationFormDefinitionId.Value)),
			_ => candidates.Where(row => row.WorkflowDefinitionId.HasValue && Enumerable.Contains(ids, row.WorkflowDefinitionId.Value))
		};
		var linked = await AsyncExecuter.ToListAsync(candidates.OrderBy(row => row.Id));
		var audience = new Dictionary<Guid, List<AdmissionPublicationVersionCountDto>>();
		if (linked.Count > 0)
		{
			var scope = await population.GetVisiblePopulationAsync(candidates);
			if (scope == null)
			{
				result.BlockingReasons.Add("An administrator with access to all linked offerings and their admission records must apply this version.");
				if (request != null) throw Blocked(result.BlockingReasons[0]);
				return result;
			}
			if (request != null)
				foreach (var offering in linked) await intakeLock.AcquireAndRefreshAsync(offering);
			audience = await population.ReadAsync(scope, linked, versions, purpose);
		}
		var cycleIds = linked.Select(row => row.AdmissionCycleId).Distinct().ToArray();
		var cycleMap = (await cycles.GetListAsync(row => Enumerable.Contains(cycleIds, row.Id))).ToDictionary(row => row.Id);
		var updates = new List<(AdmissionOffering Offering, AdmissionOfferingWriteDto References)>();
		foreach (var offering in linked)
		{
			var currentId = purpose switch { AdmissionFormPurpose.Registration => offering.ApplicationFormDefinitionId,
				AdmissionFormPurpose.Inquiry => offering.InquiryFormDefinitionId, _ => offering.WorkflowDefinitionId };
			if (!currentId.HasValue || !versions.TryGetValue(currentId.Value, out var previousVersion)) throw Stale();
			var cycle = cycleMap[offering.AdmissionCycleId];
			var closed = cycle.Status is AdmissionCycleStatus.Closed or AdmissionCycleStatus.Archived ||
				AdmissionCycleWindowEvaluator.GetInstitutionDate(Clock.Now.ToUniversalTime()) > offering.GetEffectiveCloseDate(cycle.EndDate).Date;
			var reasons = new List<string>();
			var input = AdmissionOfferingConfigurationValidator.ToWriteDto(offering);
			if (!closed || purpose == AdmissionFormPurpose.Registration)
			{
				if (purpose == AdmissionFormPurpose.Inquiry) input.InquiryFormDefinitionId = result.DraftId;
				else if (purpose == AdmissionFormPurpose.Registration) input.ApplicationFormDefinitionId = result.DraftId;
				else
				{
					input.WorkflowDefinitionId = result.DraftId;
					await resolver.ResolveAsync(input, offering);
				}
				if (!closed)
				{
					var validation = await validator.ValidateDeploymentAsync(offering, input, result.DraftId);
					reasons.AddRange(AdmissionOfferingConfigurationValidator.GetBlockingErrors(validation, offering.IsActive)
						.Concat(validation.Errors.Where(error => error.Code is AdmissionFormInheritanceErrorCodes.SourceNotApproved or AdmissionFormInheritanceErrorCodes.IncompatibleSource))
						.Select(error => error.Message).Distinct().OrderBy(message => message, StringComparer.Ordinal));
				}
				updates.Add((offering, input));
			}
			var counts = audience.GetValueOrDefault(offering.Id) ?? [];
			result.Offerings.Add(new(offering.Id, offering.Name, offering.Code, previousVersion, offering.IsActive,
				closed, counts.Sum(count => count.InquiryCount), counts.Sum(count => count.InProgressCount),
				counts.Sum(count => count.FinalizedCount), reasons, counts));
		}
		result.ReviewToken = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
		{
			CurrentTenant.Id, result, OfferingStamps = linked.Select(row => row.ConcurrencyStamp)
		})));
		if (request == null) return result;
		if (request.ConcurrencyStamp != result.ConcurrencyStamp || request.ReviewToken != result.ReviewToken) throw Stale();
		var blocker = result.BlockingReasons.Concat(result.Offerings.SelectMany(row => row.BlockingReasons)).FirstOrDefault();
		if (blocker != null) throw Blocked(blocker);
		foreach (var (offering, input) in updates)
		{
			offering.PreserveInitialIntakeVersions();
			if (purpose == AdmissionFormPurpose.Registration)
				offering.ApplyRegistrationFormVersion(result.DraftId, request.UpdateAdmittedStudentDetails ?? true);
			else
				offering.ConfigureReferences(input.WorkflowDefinitionId, input.InquiryFormDefinitionId, input.ApplicationFormDefinitionId);
			await offerings.UpdateAsync(offering, autoSave: false);
		}
		return result;
	}


	internal static BusinessException Blocked(string reason) =>
		new BusinessException(AdmissionErrorCodes.OfferingConfigurationLocked, reason).WithData("Reason", reason);
	private static BusinessException Stale() => new(AdmissionErrorCodes.OfferingConcurrencyConflict,
		"The draft or its linked offerings changed. Review the latest impact and apply again.");
}
