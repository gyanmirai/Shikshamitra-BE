using System;
using System.Collections.Generic;
using Volo.Abp.Domain.Entities;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Academic.Examination.Settings;

public class ReportCardTemplateRevision : Entity<Guid>, IMultiTenant
{
	public Guid? TenantId { get; private set; }
	public Guid TemplateId { get; private set; }
	public int Number { get; private set; }
	public string GroupsJson { get; private set; } = null!;
	public string SourceDraftStamp { get; private set; } = null!;
	public Guid ActivatedById { get; private set; }
	public DateTime ActivatedAt { get; private set; }

	private ReportCardTemplateRevision() { }

	internal ReportCardTemplateRevision(Guid id, Guid tenantId, Guid templateId, int number, string groupsJson,
		string sourceDraftStamp, Guid actorId, DateTime activatedAt) : base(id)
	{
		TenantId = tenantId;
		TemplateId = templateId;
		Number = number;
		GroupsJson = groupsJson;
		SourceDraftStamp = sourceDraftStamp;
		ActivatedById = actorId;
		ActivatedAt = activatedAt;
	}

	public IReadOnlyList<ReportCardSubjectGroup> ReadGroups() => ReportCardTemplate.ReadGroups(GroupsJson);
}
