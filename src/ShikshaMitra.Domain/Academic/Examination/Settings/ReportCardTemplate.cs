using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Volo.Abp;
using Volo.Abp.Data;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Academic.Examination.Settings;

public class ReportCardTemplate : AuditedAggregateRoot<Guid>, IMultiTenant
{
	public Guid? TenantId { get; private set; }
	public Guid StandardId { get; private set; }
	public string DraftJson { get; private set; } = "[]";
	public Guid? ActiveRevisionId { get; private set; }
	public bool HasUnactivatedChanges { get; private set; }

	private ReportCardTemplate() { }

	public ReportCardTemplate(Guid id, Guid tenantId, Guid standardId) : base(id)
	{
		TenantId = tenantId;
		StandardId = standardId;
	}

	public IReadOnlyList<ReportCardSubjectGroup> ReadDraft() => ReadGroups(DraftJson);

	public void SaveDraft(IReadOnlyList<ReportCardSubjectGroup>? groups, IReadOnlyDictionary<Guid, string> assignedSubjects)
	{
		DraftJson = JsonSerializer.Serialize(NormalizeGroups(groups, assignedSubjects));
		HasUnactivatedChanges = true;
	}

	public ReportCardTemplateRevision Activate(Guid revisionId, ReportCardTemplateRevision? previous, Guid actorId,
		DateTime activatedAt, IReadOnlyDictionary<Guid, string> assignedSubjects)
	{
		if (!HasUnactivatedChanges)
			throw new AbpDbConcurrencyException();

		NormalizeGroups(ReadDraft(), assignedSubjects);
		var revision = new ReportCardTemplateRevision(revisionId, TenantId!.Value, Id, (previous?.Number ?? 0) + 1,
			DraftJson, ConcurrencyStamp, actorId, activatedAt);
		ActiveRevisionId = revision.Id;
		HasUnactivatedChanges = false;
		return revision;
	}

	internal static IReadOnlyList<ReportCardSubjectGroup> ReadGroups(string json) =>
		JsonSerializer.Deserialize<ReportCardSubjectGroup[]>(json) ?? throw new InvalidOperationException("Report card template groups are missing.");

	private static IReadOnlyList<ReportCardSubjectGroup> NormalizeGroups(IReadOnlyList<ReportCardSubjectGroup>? groups,
		IReadOnlyDictionary<Guid, string> assignedSubjects)
	{
		if (groups is null || groups.Count > 12)
			throw new BusinessException(ReportCardTemplateErrorCodes.InvalidGroups);

		var usedSubjects = new HashSet<Guid>();
		var labels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		var normalized = new List<ReportCardSubjectGroup>(groups.Count);
		foreach (var group in groups)
		{
			var label = group?.Label?.Trim();
			if (label is null || label.Length is < 1 or > 80)
				throw new BusinessException(ReportCardTemplateErrorCodes.InvalidLabel);
			if (!labels.Add(label))
				throw new BusinessException(ReportCardTemplateErrorCodes.DuplicateLabel);
			if (group?.SubjectIds is not { Count: >= 2 and <= 8 } subjectIds)
				throw new BusinessException(ReportCardTemplateErrorCodes.InvalidSubjects);
			foreach (var subjectId in subjectIds)
			{
				if (!assignedSubjects.ContainsKey(subjectId))
					throw new BusinessException(ReportCardTemplateErrorCodes.SubjectNotAssigned);
				if (!usedSubjects.Add(subjectId))
					throw new BusinessException(ReportCardTemplateErrorCodes.SubjectUsedMoreThanOnce);
			}
			normalized.Add(new(label, subjectIds));
		}

		if (assignedSubjects.Any(subject => !usedSubjects.Contains(subject.Key) && labels.Contains(subject.Value.Trim())))
			throw new BusinessException(ReportCardTemplateErrorCodes.StandaloneSubjectLabel);
		return normalized;
	}
}

public record ReportCardSubjectGroup(string Label, IReadOnlyList<Guid> SubjectIds);
