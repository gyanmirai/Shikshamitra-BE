using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Domain.Finance.Fees.Settings;
using ShikshaMitra.Domain.Finance.Fees.Settings.PaymentTerms;
using ShikshaMitra.Finance.Fees.Settings.FeeStructures;
using ShikshaMitra.Finance.Fees.Settings.PaymentTerms.Dtos;
using ShikshaMitra.TenantSettings.Standards;

namespace ShikshaMitra.Finance.Fees.Settings.PaymentTerms;

public partial class PaymentTermAppService
{
	private sealed class PaymentTermListRow
	{
		public Guid Id { get; init; }
		public int TotalCount { get; init; }
		public Guid AcademicYearId { get; init; }
		public Guid BoardId { get; init; }
		public string Name { get; init; } = string.Empty;
		public string Code { get; init; } = string.Empty;
		public PaymentTermStatus Status { get; init; }
		public bool IsDefault { get; init; }
		public Guid? CurrentVersionId { get; init; }
		public List<PaymentTermListVersion> Versions { get; init; } = [];
	}

	private sealed class PaymentTermListVersion
	{
		public Guid Id { get; init; }
		public int VersionNumber { get; init; }
		public PaymentTermVersionStatus Status { get; init; }
		public int InstallmentCount { get; init; }
	}

	private static IQueryable<PaymentTerm> ListBase(IQueryable<PaymentTerm> query, PaymentTermGetListInput input)
	{
		query = query.Where(t => t.AcademicYearId == input.AcademicYearId);
		if (input.BoardId.HasValue) query = query.Where(t => t.BoardId == input.BoardId.Value);
		if (!input.IncludeArchived) query = query.Where(t => t.Status != PaymentTermStatus.Archived);
		if (input.Status.HasValue) query = query.Where(t => t.Status == input.Status.Value);
		if (!string.IsNullOrWhiteSpace(input.Search))
		{
			var search = input.Search.Trim().ToLowerInvariant();
			query = query.Where(t => t.Name.ToLower().Contains(search) || t.Code.ToLower().Contains(search));
		}
		return query;
	}

	private static IQueryable<PaymentTermListRow> ListPage(IQueryable<PaymentTerm> query, PaymentTermGetListInput input) =>
		query.OrderByDescending(t => t.CreationTime).ThenBy(t => t.Id)
			.Skip(input.SkipCount).Take(input.MaxResultCount).Select(term => new PaymentTermListRow
		{
			Id = term.Id, TotalCount = query.Count(), AcademicYearId = term.AcademicYearId, BoardId = term.BoardId,
			Name = term.Name, Code = term.Code, Status = term.Status, IsDefault = term.IsDefault,
			CurrentVersionId = term.CurrentVersionId,
			// Scalar projection bypasses Versions/Installments AutoInclude without changing aggregate reads.
			Versions = term.Versions.Select(version => new PaymentTermListVersion
			{
				Id = version.Id, VersionNumber = version.VersionNumber, Status = version.Status,
				InstallmentCount = version.Installments.Count
			}).ToList()
		});

	private sealed record ListReferenceCount(Guid TermId, int Total, int Draft);

	private static IQueryable<ListReferenceCount> ListReferenceCounts(IQueryable<FeeStructure> structures, Guid[] ids) =>
		(from structure in structures
		 from detail in structure.FeeStructureDetails
		 where detail.PaymentTermId.HasValue && Enumerable.Contains(ids, detail.PaymentTermId.Value)
		 select new { TermId = detail.PaymentTermId.Value, structure.IsLocked })
		.GroupBy(x => x.TermId)
		.Select(group => new ListReferenceCount(group.Key, group.Count(), group.Count(x => !x.IsLocked)));

	// Both totals use the same tenant-filtered reference set. The draft count is
	// deliberately independent of the caller's class scope, just like the archive guard.
	private async Task<Dictionary<Guid, (int Total, int Draft)>> ReadListReferenceCountsAsync(IEnumerable<Guid> termIds)
	{
		var ids = termIds.Distinct().ToArray();
		if (ids.Length == 0) return [];

		var structures = await feeStructureRepository.GetQueryableAsync();
		var rows = await AsyncExecuter.ToListAsync(ListReferenceCounts(structures, ids));
		return rows.ToDictionary(row => row.TermId, row => (row.Total, row.Draft));
	}

	// The first page includes archived terms for the selected board. Translate only
	// the common unfiltered list and reference projections, without reading data.
	public static async Task PrepareListPlansAsync(IQueryable<PaymentTerm> terms, IQueryable<FeeStructure> structures,
		IQueryable<Standard> standards, CancellationToken token)
	{
		var input = new PaymentTermGetListInput { AcademicYearId = Guid.Empty, BoardId = Guid.Empty, IncludeArchived = true, MaxResultCount = 10 };
		Guid[] ids = [Guid.Empty];
		await FeeSettingsQueryPreparation.PrepareAsync(ListPage(ListBase(terms, input), input), token);
		await FeeSettingsQueryPreparation.PrepareAsync(ListReferenceCounts(structures, ids), token);
		await FeeSettingsQueryPreparation.PrepareAsync(UsageRows(structures, UsageClasses(standards), ids), token);
	}

	private static PaymentTermListDto MapListDto(PaymentTermListRow term, int referencedCount)
	{
		var draft = term.Versions.FirstOrDefault(v => v.Status == PaymentTermVersionStatus.Draft);
		var published = term.Versions.Where(v => v.Status == PaymentTermVersionStatus.Published)
			.OrderByDescending(v => v.VersionNumber).FirstOrDefault();
		var current = term.CurrentVersionId.HasValue
			? term.Versions.FirstOrDefault(v => v.Id == term.CurrentVersionId.Value)
			: term.Versions.OrderByDescending(v => v.VersionNumber).FirstOrDefault();
		var latest = draft ?? published ?? current;
		return new PaymentTermListDto
		{
			Id = term.Id, Name = term.Name, Code = term.Code, AcademicYearId = term.AcademicYearId,
			BoardId = term.BoardId, IsDefault = term.IsDefault,
			Status = term.Status == PaymentTermStatus.Archived ? PaymentTermLifecycleStatus.Archived :
				draft != null ? PaymentTermLifecycleStatus.Draft : PaymentTermLifecycleStatus.Active,
			CurrentVersionNumber = latest?.VersionNumber ?? 0,
			PublishedVersionId = published?.Id, PublishedVersionNumber = published?.VersionNumber,
			HasDraft = draft != null, HasPublishedVersion = published != null,
			InstallmentCount = latest?.InstallmentCount ?? 0, ReferencedStructureCount = referencedCount,
			CanDirectEdit = term.Status == PaymentTermStatus.Active && referencedCount == 0
		};
	}
}
