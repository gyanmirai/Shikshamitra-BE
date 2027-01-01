using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Domain.Finance.Fees.Settings;
using ShikshaMitra.Domain.Finance.Fees.Settings.PaymentTerms;
using ShikshaMitra.Finance.Audit;
using ShikshaMitra.Finance.Fees.Settings.FeeStructures;
using ShikshaMitra.Finance.Fees.Settings.PaymentTerms.Dtos;
using ShikshaMitra.Finance.Fees.StudentFeeAssignment;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Data;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Finance.Fees.Settings.PaymentTerms;

public partial class PaymentTermAppService
{
	private FeeStructureAppService FeeStructures =>
		LazyServiceProvider.LazyGetRequiredService<FeeStructureAppService>();

	private sealed record VersionUses(List<FeeStructure> Drafts, List<FeeStructure> Published);

	private async Task<VersionUses?> GetConfirmedVersionUsesAsync(
		PaymentTerm term, PaymentTermVersion? previousVersion, UpdatePaymentTermDraftDto input)
	{
		if (!input.UpdateExistingDraftUses && !input.UpdateExistingUses) return null;

		await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.Finance.Fees_Settings_FeeStructure.Add);
		if (input.Status != PaymentTermSaveStatus.Active ||
			previousVersion == null || input.ExpectedPublishedVersionId != previousVersion.Id)
			throw StaleDraftUsePreview();

		var uses = await GetVersionUsesAsync(term, input.UpdateExistingUses);
		if (input.ExpectedEditableDraftMappingCount != CountDraftMappings(uses.Drafts, term.Id) ||
			(input.UpdateExistingUses && input.ExpectedPublishedUseCount != uses.Published.Count) ||
			uses.Drafts.Count + uses.Published.Count == 0)
			throw StaleDraftUsePreview();

		if (uses.Published.Count > 0 &&
			(string.IsNullOrWhiteSpace(input.ExistingUsesChangeReason) || input.ExistingUsesChangeReason.Trim().Length > 500))
			throw new BusinessException(FeeStructureErrorCodes.InvalidConfiguration)
				.WithData("Errors", new[] { "Enter a reason of 500 characters or fewer to update published uses." });

		return uses;
	}

	private async Task<VersionUses> GetVersionUsesAsync(PaymentTerm term, bool includePublished, Guid? versionId = null)
	{
		var standards = await GetScopedUsageClassesAsync();
		var candidates = await AsyncExecuter.ToListAsync(await GetVersionUseCandidatesAsync(term, includePublished, versionId, standards));
		var drafts = candidates.Where(structure => !structure.IsLocked).ToList();
		var assigned = await GetAssignedDraftIdsAsync(drafts.Select(structure => structure.Id).ToArray());
		drafts.RemoveAll(structure => assigned.Contains(structure.Id));

		var published = candidates.Where(structure => structure.IsLocked).ToArray();
		return new VersionUses(drafts, published.Length == 0 ? [] : await FeeStructures.GetCurrentPublishedUsesAsync(published));
	}

	private async Task<(int DraftMappings, int PublishedStructures)> GetVersionUseCountsAsync(
		PaymentTerm term, Guid? versionId, IQueryable<UsageClass> standards)
	{
		var query = await GetVersionUseCandidatesAsync(term, includePublished: true, versionId, standards);
		// Preview needs counts only. Avoid reading and tracking the full fee structure graphs.
		var candidates = await AsyncExecuter.ToListAsync(query.Select(structure => new {
			structure.Id, structure.IsLocked,
			DraftMappings = structure.IsLocked ? 0 : structure.FeeStructureDetails.Count(detail =>
				detail.PaymentTermId == term.Id && (!versionId.HasValue || detail.PaymentTermVersionId == versionId) &&
				detail.ScheduleMode == ScheduleMode.Inherited)
		}));
		var drafts = candidates.Where(structure => !structure.IsLocked).ToList();
		var assigned = await GetAssignedDraftIdsAsync(drafts.Select(structure => structure.Id).ToArray());
		var publishedIds = candidates.Where(structure => structure.IsLocked).Select(structure => structure.Id).ToArray();
		var replaced = await PublishedFeeStructureSelection.GetReplacedIdsAsync(feeStructureRepository, publishedIds);
		return (drafts.Where(structure => !assigned.Contains(structure.Id)).Sum(structure => structure.DraftMappings),
			publishedIds.Count(id => !replaced.Contains(id)));
	}

	private async Task<IQueryable<FeeStructure>> GetVersionUseCandidatesAsync(
		PaymentTerm term, bool includePublished, Guid? versionId, IQueryable<UsageClass> standards)
	{
		var scoped = standards.Where(scope => scope.AcademicYearId == term.AcademicYearId && scope.EducationBoardId == term.BoardId);
		return (await feeStructureRepository.GetQueryableAsync())
			.Where(structure => (includePublished || !structure.IsLocked) &&
				scoped.Any(scope => scope.StandardId == structure.StandardId) &&
				structure.FeeStructureDetails.Any(detail => detail.PaymentTermId == term.Id &&
					(!versionId.HasValue || detail.PaymentTermVersionId == versionId) &&
					detail.ScheduleMode == ScheduleMode.Inherited));
	}

	private async Task<HashSet<Guid>> GetAssignedDraftIdsAsync(Guid[] ids)
	{
		if (ids.Length == 0) return [];
		using (dataFilter.Disable<ISoftDelete>())
		{
			var assignments = await LazyServiceProvider.LazyGetRequiredService<IRepository<StudentFeeStructure, Guid>>().GetQueryableAsync();
			return (await AsyncExecuter.ToListAsync(assignments
				.Where(assignment => Enumerable.Contains(ids, assignment.FeeStructureStandardId))
				.Select(assignment => assignment.FeeStructureStandardId).Distinct())).ToHashSet();
		}
	}

	private async Task UpdateVersionUsesAsync(
		PaymentTerm term, Guid previousVersionId, Guid newVersionId, VersionUses uses, string? reason)
	{
		foreach (var structure in uses.Drafts)
		{
			foreach (var detail in structure.FeeStructureDetails.Where(detail => IsInheritedUse(detail, term.Id)))
			{
				detail.AttachPaymentTerm(term.Id, newVersionId);
				if (detail.MonthlyRate.HasValue && scheduleResolver.Resolve(detail, term).AnnualAmount is decimal total)
					detail.UpdateAmount(total);
			}
		}
		if (uses.Drafts.Count > 0)
			await feeStructureRepository.UpdateManyAsync(uses.Drafts);

		foreach (var structure in uses.Published)
		{
			await FeeStructures.ApplyPublishedVersionUseAsync(structure.Id, candidate =>
			{
				foreach (var line in candidate.FeeHeads.Where(line => line.PaymentTermId == term.Id &&
					line.ScheduleMode == ScheduleMode.Inherited))
					line.PaymentTermVersionId = newVersionId;
			}, reason!.Trim());
		}

		await auditWriter.WriteAsync(term.AcademicYearId, FinanceAuditEntityTypes.PaymentTerm, term.Id,
			term.Name, FinanceAuditActions.Update, "Published a new version and updated eligible fee structure uses.",
			reason: reason?.Trim(),
			context: new
			{
				PreviousVersionId = previousVersionId,
				NewVersionId = newVersionId,
				DraftFeeStructureIds = uses.Drafts.Select(structure => structure.Id).ToArray(),
				PreviousPublicationIds = uses.Published.Select(structure => structure.Id).ToArray()
			});
	}

	private static int CountDraftMappings(IEnumerable<FeeStructure> drafts, Guid termId, Guid? versionId = null) =>
		drafts.Sum(structure => structure.FeeStructureDetails.Count(detail => IsInheritedUse(detail, termId, versionId)));

	private static bool IsInheritedUse(FeeStructureDetail detail, Guid termId, Guid? versionId = null) =>
		detail.PaymentTermId == termId && (!versionId.HasValue || detail.PaymentTermVersionId == versionId) &&
		detail.ScheduleMode == ScheduleMode.Inherited;

	private static BusinessException StaleDraftUsePreview() =>
		new BusinessException(FeeStructureErrorCodes.ConcurrencyConflict)
			.WithData("Reason", "Payment term usage changed. Reload the usage preview and try again.");
}
