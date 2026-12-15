using System;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Data;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public class AdmissionWorkflowCommandService(
	IRepository<AdmissionWorkflowDefinition, Guid> workflowRepository,
	IRepository<AdmissionOffering, Guid> offeringRepository,
	IRepository<AdmissionFormDefinition, Guid> formRepository,
	IRepository<AdmissionWorkflowGovernanceHistory, Guid> historyRepository,
	AdmissionWorkflowDefinitionStore definitionStore,
	AdmissionWorkflowValidationService validationService,
	AdmissionWorkflowGovernanceService governanceService)
	: ApplicationService, ITransientDependency
{
	public async Task<AdmissionWorkflowDto> CreateAsync(CreateUpdateAdmissionWorkflowDto input)
	{
		await Deployment.LockAsync();
		AdmissionWorkflowDefinitionStore.EnsureWritableJourney(input, allowEmpty: true);
		await EnsureStageFormsNotDeletedAsync(input);
		var id = GuidGenerator.Create();
		var code = AdmissionSettingsCode.ForCreate(input.Code, "WF", id);
		await EnsureNameAvailableAsync(input.Name);
		await EnsureCodeVersionAvailableAsync(code, 1);
		await EnsurePublishedInquiryFormAsync(input.DefaultInquiryFormDefinitionId);
		var workflow = new AdmissionWorkflowDefinition(
			id, CurrentTenant.Id, input.Name, code, description: input.Description,
			ownerUserId: CurrentUser.Id,
			defaultInquiryFormDefinitionId: input.DefaultInquiryFormDefinitionId);
		// Keep the value explicit at the application boundary as a safeguard for
		// databases where the repair migration has not been applied yet.
		workflow.IsDeleted = false;
		await workflowRepository.InsertAsync(workflow, autoSave: true);
		await definitionStore.ReplaceChildrenAsync(workflow.Id, input);
		await governanceService.RecordAsync(workflow, AdmissionWorkflowGovernanceAction.Created,
			null, CurrentUser.Id);
		await CurrentUnitOfWork!.SaveChangesAsync();
		return await definitionStore.GetDtoAsync(workflow);
	}

	public async Task<AdmissionWorkflowDto> UpdateAsync(Guid id, CreateUpdateAdmissionWorkflowDto input)
	{
		await Deployment.LockAsync();
		var workflow = await definitionStore.GetAsync(id);
		AdmissionWorkflowDefinitionStore.EnsureWritableJourney(input);
		await EnsureStageFormsNotDeletedAsync(input);
		workflow.PrepareForEdit();
		EnsureConcurrency(workflow, input.ConcurrencyStamp);
		var code = AdmissionSettingsCode.ForUpdate(input.Code, workflow.Code);
		if (workflow.ParentVersionId.HasValue &&
			!string.Equals(workflow.Code, code, StringComparison.Ordinal))
		{
			throw new BusinessException(AdmissionWorkflowErrorCodes.CodeAlreadyExists,
				"Workflow code cannot change inside a version history.");
		}
		await EnsureCodeVersionAvailableAsync(code, workflow.Version, workflow.Id);
		await EnsureNameAvailableAsync(input.Name, workflow.Code);
		await EnsurePublishedInquiryFormAsync(input.DefaultInquiryFormDefinitionId);
		workflow.UpdateDetails(input.Name, code, input.Description);
		workflow.SetDefaultInquiryForm(input.DefaultInquiryFormDefinitionId);
		await definitionStore.ReplaceChildrenAsync(id, input);
		await workflowRepository.UpdateAsync(workflow, autoSave: true);
		return await definitionStore.GetDtoAsync(workflow);
	}

	public Task DeleteAsync(Guid id, string? concurrencyStamp = null) =>
		LazyServiceProvider.LazyGetRequiredService<IAdmissionSettingsDeletionAppService>()
			.DeleteAsync(AdmissionSettingKind.Workflow, id, concurrencyStamp);

	public async Task<AdmissionWorkflowDto> CloneAsync(Guid id, CloneAdmissionWorkflowDto input)
	{
		await Deployment.LockAsync();
		var source = await definitionStore.GetAsync(id);
		await definitionStore.EnsureSupportedStagesAsync(source.Id);
		var cloneId = GuidGenerator.Create();
		var code = AdmissionSettingsCode.ForCreate(input.Code, "WF", cloneId);
		var cloneName = await ResolveCloneNameAsync(source.Name, input.Name);
		await EnsureCodeVersionAvailableAsync(code, 1);
		var clone = new AdmissionWorkflowDefinition(
			cloneId, CurrentTenant.Id, cloneName, code, description: input.Description,
			ownerUserId: CurrentUser.Id,
			defaultInquiryFormDefinitionId: source.DefaultInquiryFormDefinitionId);
		clone.IsDeleted = false;
		await workflowRepository.InsertAsync(clone, autoSave: true);
		await definitionStore.CopyChildrenAsync(source.Id, clone.Id);
		await governanceService.RecordAsync(clone, AdmissionWorkflowGovernanceAction.Created,
			null, CurrentUser.Id, "Cloned from an existing workflow.");
		await CurrentUnitOfWork!.SaveChangesAsync();
		return await definitionStore.GetDtoAsync(clone);
	}

	public async Task<AdmissionWorkflowDto> CreateNewVersionAsync(Guid id)
	{
		await Deployment.LockAsync();
		await AcquirePublicationLockAsync(id);
		var source = await definitionStore.GetAsync(id);
		if (IsPending(source.Status))
			throw new BusinessException(AdmissionWorkflowErrorCodes.DraftRequired,
				"Publish the current draft before creating another version.");
		var query = await workflowRepository.GetQueryableAsync();
		var versions = await AsyncExecuter.ToListAsync(query.Where(workflow => workflow.Code == source.Code));
		var existingDraft = versions.Where(workflow => IsPending(workflow.Status))
			.OrderByDescending(workflow => workflow.Version).FirstOrDefault();
		if (existingDraft != null)
			throw ExistingDraftRequired(existingDraft);
		await definitionStore.EnsureSupportedStagesAsync(source.Id);
		var version = new AdmissionWorkflowDefinition(
			GuidGenerator.Create(), CurrentTenant.Id, source.Name, source.Code,
			versions.Max(workflow => workflow.Version) + 1, source.Id, source.Description,
			CurrentUser.Id, source.DefaultInquiryFormDefinitionId);
		version.IsDeleted = false;
		version.RecordVersionCreated(source.Id);
		await workflowRepository.InsertAsync(version, autoSave: true);
		await definitionStore.CopyChildrenAsync(source.Id, version.Id);
		await governanceService.RecordAsync(version, AdmissionWorkflowGovernanceAction.Created,
			null, CurrentUser.Id, $"Created from version {source.Version}.");
		await CurrentUnitOfWork!.SaveChangesAsync();
		return await definitionStore.GetDtoAsync(version);
	}

	public async Task<AdmissionWorkflowValidationResultDto> ValidateAsync(Guid id)
	{
		var workflow = await definitionStore.GetAsync(id);
		var validation = await validationService.ValidateAsync(workflow, checkPublishedVersion: IsPending(workflow.Status));
		if (!validation.IsValid || workflow.Status != AdmissionWorkflowStatus.Draft) return validation;
		var fromStatus = workflow.Status;
		workflow.MarkValidated(CurrentUser.Id, Clock.Now);
		await governanceService.RecordAsync(workflow, AdmissionWorkflowGovernanceAction.Validated,
			fromStatus, CurrentUser.Id);
		await workflowRepository.UpdateAsync(workflow, autoSave: true);
		return validation;
	}

	internal async Task<AdmissionPublicationImpactDto> GetPublicationImpactAsync(Guid id)
	{
		var workflow = await definitionStore.GetAsync(id);
		var impact = await Deployment.WorkflowAsync(workflow);
		var validation = await validationService.ValidateAsync(workflow, checkPublishedVersion: true);
		impact.BlockingReasons.AddRange(validation.Issues.Where(issue => issue.Severity == AdmissionWorkflowValidationSeverity.Error)
			.Select(issue => issue.Message).Except(impact.BlockingReasons, StringComparer.Ordinal));
		return impact;
	}

	private AdmissionVersionDeploymentService Deployment => LazyServiceProvider.LazyGetRequiredService<AdmissionVersionDeploymentService>();

	private Task EnsureStageFormsNotDeletedAsync(CreateUpdateAdmissionWorkflowDto input) => Deployment.EnsureNoDeletedFormsAsync(
		input.Stages.Where(stage => stage.StageType == AdmissionWorkflowStageType.Form)
			.Select(stage => AdmissionFormStageAccessService.ReadFormDefinitionId(stage.ConfigurationJson)).OfType<Guid>());

	public Task<AdmissionWorkflowDto> PublishAsync(Guid id, string? concurrencyStamp) => PublishCoreAsync(id, concurrencyStamp, null);

	internal Task<AdmissionWorkflowDto> ApplyVersionAsync(Guid id, ApplyAdmissionVersionDto input) =>
		PublishCoreAsync(id, input.ConcurrencyStamp, input);

	private async Task<AdmissionWorkflowDto> PublishCoreAsync(Guid id, string? concurrencyStamp, ApplyAdmissionVersionDto? request)
	{
		if (request?.UpdateAdmittedStudentDetails.HasValue == true)
			throw AdmissionVersionDeploymentService.Blocked("Choose a student audience only for a Registration form update.");
		await Deployment.LockAsync();
		await AcquirePublicationLockAsync(id);
		var workflow = await definitionStore.GetAsync(id);
		if (workflow.Status == AdmissionWorkflowStatus.Published)
		{
			if (request != null && workflow.GetProperty<string>(AdmissionFormVersionFamilyService.AppliedReview) != request.ReviewToken)
				throw AdmissionVersionDeploymentService.Blocked("This version was published using a different review. Refresh the page.");
			return await definitionStore.GetDtoAsync(workflow);
		}
		EnsureConcurrency(workflow, concurrencyStamp);
		if (workflow.Status is not (AdmissionWorkflowStatus.Draft or AdmissionWorkflowStatus.Validated or
			AdmissionWorkflowStatus.Approved or AdmissionWorkflowStatus.Scheduled))
			throw new BusinessException(AdmissionWorkflowErrorCodes.InvalidGovernanceTransition);
		await EnsureNameAvailableAsync(workflow.Name, workflow.Code);
		await EnsureValidAsync(workflow, checkPublishedVersion: true);
		if (request != null)
		{
			await Deployment.WorkflowAsync(workflow, request);
			workflow.SetProperty(AdmissionFormVersionFamilyService.AppliedReview, request.ReviewToken);
		}
		else if (workflow.Version > 1 && await Deployment.HasLinkedWorkflowsAsync(workflow))
			throw AdmissionVersionDeploymentService.Blocked("Review changes and impact before applying this version to linked offerings.");
		if (workflow.Status == AdmissionWorkflowStatus.Draft)
		{
			var fromStatus = workflow.Status;
			workflow.MarkValidated(CurrentUser.Id, Clock.Now);
			await governanceService.RecordAsync(workflow, AdmissionWorkflowGovernanceAction.Validated,
				fromStatus, CurrentUser.Id);
		}
		await PublishNowAsync(workflow, CurrentUser.Id, "Direct publication");
		return await definitionStore.GetDtoAsync(workflow);
	}

	public async Task<AdmissionWorkflowDto> SubmitForApprovalAsync(Guid id, SubmitAdmissionWorkflowDto input)
	{
		if (!(await governanceService.GetSettingsAsync()).MakerCheckerEnabled)
			throw new BusinessException(AdmissionWorkflowErrorCodes.MakerCheckerDisabled,
				"Maker-checker governance is not enabled for this school.");
		var actorId = CurrentUser.Id ?? throw new BusinessException(AdmissionWorkflowErrorCodes.ApproverUnavailable);
		var workflow = await definitionStore.GetAsync(id);
		EnsureConcurrency(workflow, input.ConcurrencyStamp);
		await governanceService.EnsureApproverAsync(input.ApproverUserId);
		await EnsureValidAsync(workflow);
		if (workflow.Status == AdmissionWorkflowStatus.Draft)
		{
			var validationFrom = workflow.Status;
			workflow.MarkValidated(actorId, Clock.Now);
			await governanceService.RecordAsync(workflow, AdmissionWorkflowGovernanceAction.Validated,
				validationFrom, actorId);
		}
		var fromStatus = workflow.Status;
		workflow.SubmitForApproval(actorId, input.ApproverUserId, input.ChangeReason, Clock.Now);
		await governanceService.RecordAsync(workflow, AdmissionWorkflowGovernanceAction.Submitted,
			fromStatus, actorId, input.ChangeReason, input.ApproverUserId);
		await workflowRepository.UpdateAsync(workflow, autoSave: false);
		await CurrentUnitOfWork!.SaveChangesAsync();
		return await definitionStore.GetDtoAsync(workflow);
	}

	public async Task<AdmissionWorkflowDto> ApproveAsync(Guid id, DecideAdmissionWorkflowDto input)
	{
		var actorId = CurrentUser.Id ?? throw new BusinessException(AdmissionWorkflowErrorCodes.ApproverUnavailable);
		var workflow = await definitionStore.GetAsync(id);
		EnsureConcurrency(workflow, input.ConcurrencyStamp);
		var fromStatus = workflow.Status;
		workflow.Approve(actorId, Clock.Now);
		await governanceService.RecordAsync(workflow, AdmissionWorkflowGovernanceAction.Approved,
			fromStatus, actorId, input.Reason);
		await workflowRepository.UpdateAsync(workflow, autoSave: false);
		await CurrentUnitOfWork!.SaveChangesAsync();
		return await definitionStore.GetDtoAsync(workflow);
	}

	public async Task<AdmissionWorkflowDto> RejectAsync(Guid id, DecideAdmissionWorkflowDto input)
	{
		var actorId = CurrentUser.Id ?? throw new BusinessException(AdmissionWorkflowErrorCodes.ApproverUnavailable);
		var workflow = await definitionStore.GetAsync(id);
		EnsureConcurrency(workflow, input.ConcurrencyStamp);
		var fromStatus = workflow.Status;
		workflow.Reject(actorId, RequireReason(input.Reason));
		await governanceService.RecordAsync(workflow, AdmissionWorkflowGovernanceAction.Rejected,
			fromStatus, actorId, input.Reason);
		await workflowRepository.UpdateAsync(workflow, autoSave: false);
		await CurrentUnitOfWork!.SaveChangesAsync();
		return await definitionStore.GetDtoAsync(workflow);
	}

	// Keep the existing endpoint contract for older clients; publication is always immediate.
	public Task<AdmissionWorkflowDto> PublishWithGovernanceAsync(Guid id, PublishAdmissionWorkflowDto input) =>
		PublishAsync(id, input.ConcurrencyStamp);

	public async Task<AdmissionWorkflowDto> CreateRollbackDraftAsync(Guid sourceId, RollbackAdmissionWorkflowDto input)
	{
		await Deployment.LockAsync();
		await AcquirePublicationLockAsync(sourceId);
		var source = await definitionStore.GetAsync(sourceId);
		if (IsPending(source.Status))
			throw new BusinessException(AdmissionWorkflowErrorCodes.InvalidGovernanceTransition,
				"Rollback can only start from a historical published, superseded, or archived version.");
		var reason = RequireReason(input.ChangeReason);
		var query = await workflowRepository.GetQueryableAsync();
		var versions = await AsyncExecuter.ToListAsync(query.Where(workflow => workflow.Code == source.Code));
		var existingDraft = versions.Where(workflow => IsPending(workflow.Status))
			.OrderByDescending(workflow => workflow.Version).FirstOrDefault();
		if (existingDraft != null)
			throw ExistingDraftRequired(existingDraft);
		var rollback = new AdmissionWorkflowDefinition(GuidGenerator.Create(), CurrentTenant.Id, source.Name, source.Code,
			versions.Max(workflow => workflow.Version) + 1, source.Id, source.Description, CurrentUser.Id,
			source.DefaultInquiryFormDefinitionId);
		rollback.IsDeleted = false;
		rollback.RecordVersionCreated(source.Id);
		rollback.RecordRollbackSource(source.Id, reason);
		await workflowRepository.InsertAsync(rollback, autoSave: true);
		await definitionStore.CopyChildrenAsync(source.Id, rollback.Id);
		await governanceService.RecordAsync(rollback, AdmissionWorkflowGovernanceAction.RollbackDraftCreated,
			null, CurrentUser.Id, reason);
		await CurrentUnitOfWork!.SaveChangesAsync();
		return await definitionStore.GetDtoAsync(rollback);
	}

	// Historical schedules remain stored but no longer trigger unattended publication.
	public Task PublishScheduledAsync(Guid id) => Task.CompletedTask;

	public async Task<AdmissionWorkflowDto> ArchiveAsync(Guid id, string? concurrencyStamp = null)
	{
		var workflow = await definitionStore.GetAsync(id);
		EnsureConcurrency(workflow, concurrencyStamp);
		var query = await offeringRepository.GetQueryableAsync();
		var activeOfferingCount = await AsyncExecuter.CountAsync(query.Where(offering => offering.WorkflowDefinitionId == id && offering.IsActive));
		if (activeOfferingCount > 0)
		{
			var reason = $"This workflow cannot be archived because it is currently used by {activeOfferingCount} active admission offering{(activeOfferingCount == 1 ? "" : "s")}. Deactivate them or replace their workflow before archiving.";
			throw new BusinessException(AdmissionWorkflowErrorCodes.WorkflowInUse,
				reason).WithData("ActiveOfferingCount", activeOfferingCount).WithData("Reason", reason);
		}
		var fromStatus = workflow.Status;
		workflow.Archive();
		await governanceService.RecordAsync(workflow, AdmissionWorkflowGovernanceAction.Archived,
			fromStatus, CurrentUser.Id);
		await workflowRepository.UpdateAsync(workflow, autoSave: true);
		return await definitionStore.GetDtoAsync(workflow);
	}

	public async Task<AdmissionWorkflowDto> ReopenAsync(Guid id, string? concurrencyStamp = null)
	{
		await AcquirePublicationLockAsync(id);
		var workflow = await definitionStore.GetAsync(id);
		EnsureConcurrency(workflow, concurrencyStamp);
		var history = (await historyRepository.GetListAsync(item => item.WorkflowDefinitionId == id))
			.OrderByDescending(item => item.OccurredAt).ThenByDescending(item => item.CreationTime).ToList();
		if ((workflow.Status is AdmissionWorkflowStatus.Published or AdmissionWorkflowStatus.Superseded) &&
			history.FirstOrDefault()?.Action == AdmissionWorkflowGovernanceAction.Reopened)
			return await definitionStore.GetDtoAsync(workflow);

		var archivedFrom = history.FirstOrDefault(item => item.Action == AdmissionWorkflowGovernanceAction.Archived)
			?.FromStatus ?? AdmissionWorkflowStatus.Published;
		var query = await workflowRepository.GetQueryableAsync();
		var anotherVersionPublished = await AsyncExecuter.AnyAsync(query.Where(item =>
			item.Id != id && item.Code == workflow.Code && item.Status == AdmissionWorkflowStatus.Published));
		if (workflow.Status == AdmissionWorkflowStatus.Archived && !anotherVersionPublished &&
			archivedFrom == AdmissionWorkflowStatus.Published)
			await EnsureNameAvailableAsync(workflow.Name, workflow.Code);
		workflow.Reopen(archivedFrom, anotherVersionPublished);
		await governanceService.RecordAsync(workflow, AdmissionWorkflowGovernanceAction.Reopened,
			AdmissionWorkflowStatus.Archived, CurrentUser.Id);
		await workflowRepository.UpdateAsync(workflow, autoSave: true);
		return await definitionStore.GetDtoAsync(workflow);
	}

	private async Task AcquirePublicationLockAsync(Guid id)
	{
		var query = await workflowRepository.GetQueryableAsync();
		// Project only the stable family key so the workflow is loaded after a waiting lock is granted.
		var code = await AsyncExecuter.SingleOrDefaultAsync(query.Where(item => item.Id == id).Select(item => item.Code));
		if (code != null)
			await LazyServiceProvider.LazyGetRequiredService<IAdmissionWorkflowPublicationLock>()
				.AcquireAsync(CurrentTenant.Id, code);
	}

	private async Task PublishNowAsync(AdmissionWorkflowDefinition workflow, Guid? actorId, string reason)
	{
		var fromStatus = workflow.Status;
		var query = await workflowRepository.GetQueryableAsync();
		var previous = await AsyncExecuter.ToListAsync(query.Where(item => item.Code == workflow.Code &&
			item.Id != workflow.Id && item.Status == AdmissionWorkflowStatus.Published));
		foreach (var published in previous)
		{
			published.Supersede();
			await governanceService.RecordAsync(published, AdmissionWorkflowGovernanceAction.Superseded,
				AdmissionWorkflowStatus.Published, actorId, $"Superseded by version {workflow.Version}.");
			await workflowRepository.UpdateAsync(published, autoSave: false);
		}
		workflow.Publish(actorId, Clock.Now, reason);
		await governanceService.RecordAsync(workflow, AdmissionWorkflowGovernanceAction.Published,
			fromStatus, actorId, reason);
		await workflowRepository.UpdateAsync(workflow, autoSave: false);
		await CurrentUnitOfWork!.SaveChangesAsync();
	}

	private async Task EnsureValidAsync(AdmissionWorkflowDefinition workflow, bool checkPublishedVersion = false)
	{
		var validation = await validationService.ValidateAsync(workflow, checkPublishedVersion);
		if (!validation.IsValid)
		{
			var unchanged = validation.Issues.Find(issue => issue.Code == AdmissionWorkflowErrorCodes.VersionUnchanged);
			if (unchanged != null)
				throw new BusinessException(unchanged.Code, unchanged.Message).WithData("Reason", unchanged.Message);

			var endingIssue = validation.Issues.Find(issue => issue.Code is
				AdmissionWorkflowErrorCodes.InvalidFinalStage or AdmissionWorkflowErrorCodes.NoStages);
			throw new BusinessException(
				endingIssue == null ? AdmissionWorkflowErrorCodes.InvalidTransition : AdmissionWorkflowErrorCodes.InvalidFinalStage,
				endingIssue?.Message ?? "Workflow validation failed.")
				.WithData("ValidationIssues", validation.Issues.Select(issue => issue.Code).ToArray());
		}
	}

	private async Task EnsurePublishedInquiryFormAsync(Guid? formDefinitionId)
	{
		if (!formDefinitionId.HasValue) return;
		var form = await formRepository.FindAsync(formDefinitionId.Value);
		if (form is null || form.Status != AdmissionFormStatus.Published ||
			form.Purpose != AdmissionFormPurpose.Inquiry)
		{
			throw new BusinessException(AdmissionWorkflowErrorCodes.InvalidInquiryForm,
				"Select a published Inquiry form for this workflow.");
		}
	}

	private async Task EnsureNameAvailableAsync(string name, string? familyCode = null)
	{
		if (await IsNameAvailableAsync(name, familyCode)) return;
		throw new BusinessException(AdmissionWorkflowErrorCodes.NameAlreadyExists,
			"A workflow with this name already exists. Enter a different name.");
	}

	private async Task<string> ResolveCloneNameAsync(string sourceName, string requestedName)
	{
		var defaultName = BuildCloneName(sourceName, 1);
		if (!string.Equals(NormalizeName(requestedName), NormalizeName(defaultName), StringComparison.Ordinal))
		{
			await EnsureNameAvailableAsync(requestedName);
			return requestedName;
		}

		for (var copyNumber = 1; copyNumber < int.MaxValue; copyNumber++)
		{
			var candidate = BuildCloneName(sourceName, copyNumber);
			if (await IsNameAvailableAsync(candidate)) return candidate;
		}

		throw new BusinessException(AdmissionWorkflowErrorCodes.NameAlreadyExists,
			"A unique workflow copy name could not be generated. Enter a different name.");
	}

	private async Task<bool> IsNameAvailableAsync(string name, string? familyCode = null)
	{
		var normalizedName = NormalizeName(Check.NotNullOrWhiteSpace(name, nameof(name), AdmissionWorkflowConsts.MaxNameLength));
		await LazyServiceProvider.LazyGetRequiredService<IAdmissionWorkflowNameLock>()
			.AcquireAsync(CurrentTenant.Id, normalizedName);
		var tenantId = CurrentTenant.Id;
		var query = await workflowRepository.GetQueryableAsync();
		// Versions deliberately share a family name. Archived independent families still reserve theirs.
		var names = await AsyncExecuter.ToListAsync(query.Where(workflow =>
			workflow.TenantId == tenantId && !workflow.IsDeleted &&
			(familyCode == null || workflow.Code != familyCode)).Select(workflow => workflow.Name));
		// Compare using the same invariant normalization as the lock, independent of database collation.
		return !names.Any(existing => string.Equals(NormalizeName(existing), normalizedName, StringComparison.Ordinal));
	}

	private static string NormalizeName(string name) => name.Trim().ToUpperInvariant();

	private static string BuildCloneName(string sourceName, int copyNumber)
	{
		var suffix = copyNumber == 1 ? " Copy" : $" Copy {copyNumber}";
		var prefix = sourceName.Trim();
		var maxPrefixLength = AdmissionWorkflowConsts.MaxNameLength - suffix.Length;
		if (prefix.Length > maxPrefixLength) prefix = prefix[..maxPrefixLength].TrimEnd();
		return prefix + suffix;
	}

	private static BusinessException ExistingDraftRequired(AdmissionWorkflowDefinition draft) =>
		new BusinessException(AdmissionWorkflowErrorCodes.DraftRequired,
			"A draft version already exists for this workflow. Open the existing draft to continue editing.")
			.WithData("DraftId", draft.Id);

	private async Task EnsureCodeVersionAvailableAsync(string code, int version, Guid? excludingId = null)
	{
		var normalizedCode = NormalizeCode(code);
		var query = await workflowRepository.GetQueryableAsync();
		if (await AsyncExecuter.AnyAsync(query.Where(workflow =>
			workflow.Code == normalizedCode && workflow.Version == version &&
			(!excludingId.HasValue || workflow.Id != excludingId.Value))))
		{
			throw new BusinessException(AdmissionWorkflowErrorCodes.CodeAlreadyExists,
				"A workflow with this code and version already exists.");
		}
	}

	private static void EnsureConcurrency(AdmissionWorkflowDefinition workflow, string? stamp)
	{
		if (string.IsNullOrWhiteSpace(stamp) ||
			!string.Equals(workflow.ConcurrencyStamp, stamp, StringComparison.Ordinal))
		{
			throw new BusinessException(AdmissionWorkflowErrorCodes.ConcurrencyConflict,
				"The workflow changed after it was opened. Reload and try again.");
		}
	}

	private static string NormalizeCode(string code) => code.Trim().ToUpperInvariant();

	private static bool IsPending(AdmissionWorkflowStatus status) => status is AdmissionWorkflowStatus.Draft or
		AdmissionWorkflowStatus.Validated or AdmissionWorkflowStatus.SubmittedForApproval or
		AdmissionWorkflowStatus.Approved or AdmissionWorkflowStatus.Scheduled;

	private static string RequireReason(string? reason)
	{
		if (string.IsNullOrWhiteSpace(reason))
			throw new BusinessException(AdmissionWorkflowErrorCodes.ChangeReasonRequired,
				"Enter a change reason before continuing.");
		return Check.Length(reason.Trim(), nameof(reason), AdmissionWorkflowConsts.MaxReasonLength)!;
	}
}
