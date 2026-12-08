using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Data;
using Volo.Abp.Uow;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

[Authorize, RemoteService(false)]
public class AdmissionSettingsDeletionAppService(
	AdmissionSettingsDeletionAccess access,
	AdmissionSettingsDeletionDependencies dependencies,
	AdmissionSettingsDeletionEvidence evidence,
	AdmissionVersionDeploymentService deployment,
	IAdmissionOfferingConfigurationLock offeringLock,
	IAdmissionPublicInquirySubmissionLock publicLinkLock,
	IAdmissionAssessmentResourceLock assessmentLock,
	AdmissionWorkflowDefinitionStore workflowStore) : ApplicationService, IAdmissionSettingsDeletionAppService
{
	private const string InUse = "A saved inquiry or application has used this setting. It cannot be deleted.";
	private const string LinkedSettings = "Delete the linked settings first, one at a time.";
	private const string PermissionRequired = "You don’t have permission to delete this setting.";

	public async Task<AdmissionSettingsDeletionReviewDto> GetAsync(string kind, Guid id)
	{
		await access.AuthorizeKindAsync(kind, requireView: true);
		var target = await dependencies.FindAsync(kind, id);
		await access.AuthorizeTargetAsync(target);
		var states = new Dictionary<(string Kind, Guid Id), DeletionState>();
		var root = await EvaluateAsync(target, states);
		var rows = new List<AdmissionSettingsDeletionDependencyDto>();
		var records = new HashSet<AdmissionSettingsDeletionRecordDto>(root.Usage.Records);
		var rendered = new HashSet<(string Kind, Guid Id)> { (target.Kind, target.Id) };
		foreach (var child in root.Children)
			await AddDependencyRowsAsync(states[(child.Kind, child.Id)], states, rows, records, rendered, root.HasRecordUse);
		rows.AddRange(root.OtherDependencies.Where(row => !rows.Contains(row)));
		if (target.Kind != AdmissionSettingKind.Cycle) await AddOfferingPeriodContextsAsync(rows, states);
		return new(target.ToDto(), root.CanDelete, rows, root.HasRecordUse ? InUse : root.OtherDependencies.FirstOrDefault()?.Reason,
			records.OrderBy(record => record.Label).ThenBy(record => record.Number).Take(10).ToList());
	}

	[UnitOfWork(isTransactional: true)]
	public async Task DeleteAsync(string kind, Guid id, string? concurrencyStamp)
	{
		await access.AuthorizeKindAsync(kind, requireView: kind is AdmissionSettingKind.Slot or AdmissionSettingKind.PublicLink);
		// Reference creation and settings deletion serialize on the same locks. Take the deployment lock first,
		// then the relevant intake or assessment lock, and read all blockers again before writing.
		await deployment.LockAsync();
		if (kind == AdmissionSettingKind.PublicLink) await publicLinkLock.AcquireAsync(CurrentTenant.Id, id);
		if (kind is AdmissionSettingKind.Slot or AdmissionSettingKind.Offering or AdmissionSettingKind.Workflow)
			await assessmentLock.AcquireAsync(CurrentTenant.Id, kind == AdmissionSettingKind.Slot ? [id] : []);
		var target = await dependencies.FindAsync(kind, id);
		await access.AuthorizeTargetAsync(target);
		if (target.Entity is AdmissionOffering offering) await offeringLock.AcquireAndRefreshAsync(offering);
		EnsureConcurrency(target.Entity is AdmissionOffering locked ? locked.ConcurrencyStamp : target.Stamp, concurrencyStamp, kind);
		var linked = await dependencies.GetAsync(target);
		var other = await dependencies.GetOtherDependenciesAsync(target);
		var usage = await evidence.GetUsageAsync(target, includeRecordNumbers: false);
		if (linked.Count > 0 || other.Count > 0 || usage.HasUsage)
			throw CreateDeleteException(kind, linked, other.FirstOrDefault(), usage);
		if (target.Entity is AdmissionWorkflowDefinition) await workflowStore.DeleteChildrenAsync(id);
		await dependencies.DeleteAsync(target);
	}

	private async Task<DeletionState> EvaluateAsync(AdmissionDeletionTarget target,
		Dictionary<(string Kind, Guid Id), DeletionState> states)
	{
		var key = (target.Kind, target.Id);
		if (states.TryGetValue(key, out var existing)) return existing;
		var state = new DeletionState(target, await evidence.GetUsageAsync(target, includeRecordNumbers: true),
			await dependencies.GetAsync(target), await dependencies.GetOtherDependenciesAsync(target));
		states.Add(key, state);
		foreach (var child in state.Children)
			if ((await EvaluateAsync(child, states)).HasRecordUse) state.HasRecordUse = true;
		return state;
	}

	private async Task AddDependencyRowsAsync(DeletionState state, Dictionary<(string Kind, Guid Id), DeletionState> states,
		List<AdmissionSettingsDeletionDependencyDto> rows, HashSet<AdmissionSettingsDeletionRecordDto> records,
		HashSet<(string Kind, Guid Id)> rendered, bool blockedByRecords)
	{
		var item = state.Target;
		if (!rendered.Add((item.Kind, item.Id))) return;
		var (canView, canDelete) = await access.GetDependencyAccessAsync(item);
		if (!canView)
		{
			rows.Add(new(null, item.Kind, $"Linked {item.Label.ToLowerInvariant()}", item.Label, false, null, PermissionRequired));
			return;
		}
		foreach (var child in state.Children)
			await AddDependencyRowsAsync(states[(child.Kind, child.Id)], states, rows, records, rendered, blockedByRecords);
		records.UnionWith(state.Usage.Records);
		rows.AddRange(state.OtherDependencies.Where(row => !rows.Contains(row)));
		var reason = !canDelete ? PermissionRequired : state.HasRecordUse ? InUse : state.OtherDependencies.FirstOrDefault()?.Reason ??
			(state.Children.Count > 0 ? DescribeLinkedSettings(state.Children, rows) : blockedByRecords ? InUse : null);
		rows.Add(new(item.Id, item.Kind, item.Name, item.Label, canDelete && state.CanDelete && !blockedByRecords,
			canDelete ? item.Stamp : null, reason));
	}

	private static string DescribeLinkedSettings(IReadOnlyList<AdmissionDeletionTarget> children,
		List<AdmissionSettingsDeletionDependencyDto> rows)
	{
		if (children.Count == 1)
		{
			var child = children[0];
			if (rows.Exists(row => row.Id == child.Id && row.Kind == child.Kind && row.CanDelete))
				return $"Delete {child.Name} first.";
		}
		return LinkedSettings;
	}

	private async Task AddOfferingPeriodContextsAsync(List<AdmissionSettingsDeletionDependencyDto> rows,
		Dictionary<(string Kind, Guid Id), DeletionState> states)
	{
		var offeringPeriods = rows.Where(row => row.Kind == AdmissionSettingKind.Offering && row.Id.HasValue)
			.ToDictionary(row => row.Id!.Value,
				row => ((AdmissionOffering)states[(row.Kind, row.Id!.Value)].Target.Entity).AdmissionCycleId);
		var periods = await access.GetVisiblePeriodContextsAsync(offeringPeriods.Values.Distinct().ToArray());
		if (periods.Count == 0) return;
		for (var index = 0; index < rows.Count; index++)
		{
			var row = rows[index];
			if (row is { Kind: AdmissionSettingKind.Offering, Id: Guid id } && periods.TryGetValue(offeringPeriods[id], out var period))
				rows[index] = row with { Context = period };
		}
	}

	private static void EnsureConcurrency(string current, string? stamp, string kind)
	{
		if (!string.IsNullOrWhiteSpace(stamp) && string.Equals(current, stamp, StringComparison.Ordinal)) return;
		const string message = "This setting changed after it was opened. Refresh and try again.";
		if (kind == AdmissionSettingKind.Slot) throw new AbpDbConcurrencyException(message);
		throw new BusinessException(kind switch
		{
			AdmissionSettingKind.Cycle => AdmissionErrorCodes.CycleConcurrencyConflict,
			AdmissionSettingKind.Form => "Admissions.FormConcurrencyConflict",
			AdmissionSettingKind.Workflow => AdmissionWorkflowErrorCodes.ConcurrencyConflict,
			AdmissionSettingKind.Offering => AdmissionErrorCodes.OfferingConcurrencyConflict,
			_ => AdmissionIntakeProfileErrorCodes.ConcurrencyConflict
		}, message);
	}

	private static BusinessException CreateDeleteException(string kind, IReadOnlyList<AdmissionDeletionTarget> linked,
		AdmissionSettingsDeletionDependencyDto? other, AdmissionSettingsDeletionUsage usage)
	{
		var reason = usage.HasUsage ? InUse : other?.Reason ?? LinkedSettings;
		return kind switch
		{
			AdmissionSettingKind.Cycle => new BusinessException(AdmissionErrorCodes.CycleDeleteNotAllowed, reason),
			AdmissionSettingKind.Form => new BusinessException(AdmissionFormErrorCodes.FormInUse, reason)
				.WithData("OfferingCount", linked.Count(row => row.Kind == AdmissionSettingKind.Offering))
				.WithData("ApplicationCount", usage.ApplicationCount)
				.WithData("PublicLinkCount", linked.Count(row => row.Kind == AdmissionSettingKind.PublicLink)),
			AdmissionSettingKind.Workflow => new BusinessException(AdmissionWorkflowErrorCodes.WorkflowInUse, reason),
			AdmissionSettingKind.Offering when usage.ApplicationCount > 0 => new BusinessException(AdmissionErrorCodes.OfferingHasApplications, reason),
			AdmissionSettingKind.Slot => new BusinessException(AdmissionAssessmentErrorCodes.SlotInUse, reason),
			_ => new BusinessException(AdmissionErrorCodes.SettingDeleteNotAllowed, reason)
		};
	}

	private sealed record DeletionState(AdmissionDeletionTarget Target, AdmissionSettingsDeletionUsage Usage,
		IReadOnlyList<AdmissionDeletionTarget> Children, IReadOnlyList<AdmissionSettingsDeletionDependencyDto> OtherDependencies)
	{
		public bool HasRecordUse { get; set; } = Usage.HasUsage;
		public bool CanDelete => !HasRecordUse && Children.Count == 0 && OtherDependencies.Count == 0;
	}
}
