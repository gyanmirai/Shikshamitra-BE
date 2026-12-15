using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Data;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

[RemoteService(false)]
public class AdmissionSettingsDeletionDependencies(
	IRepository<AdmissionCycle, Guid> cycles,
	IRepository<AdmissionFormDefinition, Guid> forms,
	IRepository<AdmissionWorkflowDefinition, Guid> workflows,
	IRepository<AdmissionOffering, Guid> offerings,
	IRepository<AdmissionPublicInquiryLink, Guid> links,
	IRepository<AdmissionAssessmentSlotTemplate, Guid> slots,
	IRepository<AdmissionAssessmentSession, Guid> sessions,
	IRepository<AdmissionAssessmentSessionScope, Guid> sessionScopes,
	IRepository<AdmissionWorkflowStageDefinition, Guid> stages,
	IRepository<AdmissionSeatPool, Guid> seatPools,
	IDataFilter filters) : ApplicationService, ITransientDependency
{
	internal async Task<AdmissionDeletionTarget> FindAsync(string kind, Guid id) => kind switch
	{
		AdmissionSettingKind.Cycle => ToTarget(await FindAsync(cycles, id)),
		AdmissionSettingKind.Form => ToTarget(await FindAsync(forms, id)),
		AdmissionSettingKind.Workflow => ToTarget(await FindAsync(workflows, id)),
		AdmissionSettingKind.Offering => ToTarget(await FindAsync(offerings, id)),
		AdmissionSettingKind.PublicLink => ToTarget(await FindAsync(links, id)),
		AdmissionSettingKind.Slot => ToTarget(await FindAsync(slots, id)),
		_ => throw new EntityNotFoundException("Admission setting")
	};

	internal async Task<Guid?> FindAcademicYearAsync(Guid cycleId)
	{
		using var includeHistory = filters.Disable<ISoftDelete>();
		return (await cycles.FindAsync(item => item.Id == cycleId && item.TenantId == CurrentTenant.Id))?.AcademicYearId;
	}

	internal Task<List<AdmissionCycle>> FindPeriodsAsync(Guid[] ids) =>
		cycles.GetListAsync(period => period.TenantId == CurrentTenant.Id && !period.IsDeleted && Enumerable.Contains(ids, period.Id));

	internal async Task<IReadOnlyList<AdmissionDeletionTarget>> GetAsync(AdmissionDeletionTarget target)
	{
		var id = target.Id;
		var tenant = CurrentTenant.Id;
		var result = new List<AdmissionDeletionTarget>();
		switch (target.Entity)
		{
			case AdmissionCycle:
				result.AddRange((await links.GetListAsync(link => link.TenantId == tenant && link.AdmissionCycleId == id)).Select(ToTarget));
				result.AddRange((await offerings.GetListAsync(row => row.TenantId == tenant && row.AdmissionCycleId == id)).Select(ToTarget));
				break;
			case AdmissionFormDefinition form:
				await AddFormDependenciesAsync(form, result);
				break;
			case AdmissionWorkflowDefinition:
				result.AddRange((await offerings.GetListAsync(row => row.TenantId == tenant && row.WorkflowDefinitionId == id)).Select(ToTarget));
				result.AddRange((await workflows.GetListAsync(row => row.TenantId == tenant && row.ParentVersionId == id)).Select(ToTarget));
				break;
		}
		return result.OrderBy(row => row.Kind).ThenBy(row => row.Name, StringComparer.OrdinalIgnoreCase).ThenBy(row => row.Id).ToList();
	}

	private async Task AddFormDependenciesAsync(AdmissionFormDefinition form, List<AdmissionDeletionTarget> result)
	{
		var id = form.Id;
		var tenant = CurrentTenant.Id;
		result.AddRange((await links.GetListAsync(link => link.TenantId == tenant && link.InquiryFormDefinitionId == id)).Select(ToTarget));
		result.AddRange((await offerings.GetListAsync(row => row.TenantId == tenant &&
			(row.InquiryFormDefinitionId == id || row.ApplicationFormDefinitionId == id ||
				row.AdmittedStudentFormDefinitionId == id))).Select(ToTarget));
		var candidateForms = await forms.GetListAsync(row => row.TenantId == tenant && row.Id != id &&
			(row.ParentVersionId == id || (form.Purpose == AdmissionFormPurpose.Inquiry && row.Purpose == AdmissionFormPurpose.Registration)));
		result.AddRange(candidateForms.Where(row => row.ParentVersionId == id || ReusesInquiryForm(row, id)).Select(ToTarget));

		var workflowQuery = (await workflows.GetQueryableAsync()).Where(row => row.TenantId == tenant);
		var stageQuery = (await stages.GetQueryableAsync()).Where(row => row.StageType == AdmissionWorkflowStageType.Form && row.ConfigurationJson != null &&
			(row.ConfigurationJson.ToLower().Contains(id.ToString()) || row.ConfigurationJson.ToLower().Contains(id.ToString("N"))) &&
			workflowQuery.Any(workflow => workflow.Id == row.WorkflowDefinitionId));
		var configuredForms = await AsyncExecuter.ToListAsync(stageQuery.Select(row => new { row.WorkflowDefinitionId, row.ConfigurationJson }));
		var referencingWorkflows = configuredForms.Where(row => AdmissionFormStageAccessService.ReadFormDefinitionId(row.ConfigurationJson) == id)
			.Select(row => row.WorkflowDefinitionId).Distinct().ToArray();
		result.AddRange((await AsyncExecuter.ToListAsync(workflowQuery.Where(row => row.DefaultInquiryFormDefinitionId == id ||
			Enumerable.Contains(referencingWorkflows, row.Id)))).Select(ToTarget));
	}

	private static bool ReusesInquiryForm(AdmissionFormDefinition form, Guid id) =>
		AdmissionFormInheritanceMetadataStore.ReadPolicy(form)?.Sources.Any(source => source.InquiryFormDefinitionId == id) == true;

	internal async Task<IReadOnlyList<AdmissionSettingsDeletionDependencyDto>> GetOtherDependenciesAsync(AdmissionDeletionTarget target)
	{
		if (target.Entity is not (AdmissionAssessmentSlotTemplate or AdmissionOffering or AdmissionWorkflowDefinition)) return [];
		var result = new List<AdmissionSettingsDeletionDependencyDto>();
		var id = target.Id;
		var tenant = CurrentTenant.Id;
		using var includeHistory = filters.Disable<ISoftDelete>();
		var scopeQuery = (await sessionScopes.GetQueryableAsync()).Where(scope => scope.TenantId == tenant);
		var stageQuery = (await stages.GetQueryableAsync()).Where(stage => stage.WorkflowDefinitionId == id);
		var sessionQuery = (await sessions.GetQueryableAsync()).Where(item => item.TenantId == tenant);
		Expression<Func<AdmissionAssessmentSession, bool>>? references = target.Entity switch
		{
			AdmissionAssessmentSlotTemplate => session => session.SlotTemplateId == id,
			AdmissionOffering => session => session.AdmissionOfferingId == id || scopeQuery.Any(scope => scope.SessionId == session.Id && scope.AdmissionOfferingId == id),
			AdmissionWorkflowDefinition => session => stageQuery.Any(stage => stage.Id == session.WorkflowStageDefinitionId) ||
				scopeQuery.Any(scope => scope.SessionId == session.Id && stageQuery.Any(stage => stage.Id == scope.WorkflowStageDefinitionId)),
			_ => null
		};
		if (references != null && await AsyncExecuter.AnyAsync(sessionQuery.Where(references)))
			result.Add(new(null, "assessment-session", "Linked assessment session", "Assessment session", false, null,
				"Assessment sessions use this setting, including sessions that were cancelled."));
		if (target.Entity is AdmissionOffering && await seatPools.AnyAsync(row => row.TenantId == tenant && !row.IsDeleted && row.AdmissionOfferingId == id))
			result.Add(new(null, "seat-capacity", "Linked seat capacity", "Seat capacity", false, null,
				"A seat capacity setting uses this offering."));
		return result;
	}

	internal Task DeleteAsync(AdmissionDeletionTarget target) => target.Entity switch
	{
		AdmissionCycle cycle => cycles.DeleteAsync(cycle, autoSave: true),
		AdmissionFormDefinition form => forms.DeleteAsync(form, autoSave: true),
		AdmissionWorkflowDefinition workflow => workflows.DeleteAsync(workflow, autoSave: true),
		AdmissionOffering offering => offerings.DeleteAsync(offering, autoSave: true),
		AdmissionPublicInquiryLink link => links.DeleteAsync(link, autoSave: true),
		AdmissionAssessmentSlotTemplate slot => slots.DeleteAsync(slot, autoSave: true),
		_ => throw new EntityNotFoundException("Admission setting")
	};

	private async Task<T> FindAsync<T>(IRepository<T, Guid> repository, Guid id) where T : class, IEntity<Guid>, IMultiTenant, ISoftDelete =>
		await repository.FindAsync(row => row.Id == id && row.TenantId == CurrentTenant.Id && !row.IsDeleted) ?? throw new EntityNotFoundException(typeof(T), id);

	private static AdmissionDeletionTarget ToTarget(AdmissionCycle row) =>
		new(AdmissionSettingKind.Cycle, row.Id, row.Name, row.ConcurrencyStamp, row);
	private static AdmissionDeletionTarget ToTarget(AdmissionFormDefinition row) =>
		new(AdmissionSettingKind.Form, row.Id, $"{row.Name} · v{row.Version}", row.ConcurrencyStamp, row);
	private static AdmissionDeletionTarget ToTarget(AdmissionWorkflowDefinition row) =>
		new(AdmissionSettingKind.Workflow, row.Id, $"{row.Name} · v{row.Version}", row.ConcurrencyStamp, row);
	private static AdmissionDeletionTarget ToTarget(AdmissionOffering row) =>
		new(AdmissionSettingKind.Offering, row.Id, row.Name, row.ConcurrencyStamp, row);
	private static AdmissionDeletionTarget ToTarget(AdmissionPublicInquiryLink row) =>
		new(AdmissionSettingKind.PublicLink, row.Id, row.Name, row.ConcurrencyStamp, row);
	private static AdmissionDeletionTarget ToTarget(AdmissionAssessmentSlotTemplate row) =>
		new(AdmissionSettingKind.Slot, row.Id, row.Name, row.ConcurrencyStamp, row);
}
