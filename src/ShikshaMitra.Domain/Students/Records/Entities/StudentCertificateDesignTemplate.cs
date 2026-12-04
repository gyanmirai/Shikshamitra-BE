using System;
using ShikshaMitra.Students.StudentRecords;
using Volo.Abp;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Students.Records;

public class StudentCertificateDesignTemplate : AuditedAggregateRoot<Guid>, IMultiTenant
{
	public const int MaxNameLength = 100;

	public Guid? TenantId { get; private set; }
	public StudentCertificateType CertificateType { get; private set; }
	public string Name { get; private set; } = string.Empty;
	public string NormalizedName { get; private set; } = string.Empty;
	public Guid? DraftId { get; private set; }
	public string? DraftDesignJson { get; private set; }
	public Guid? PublishedRevisionId { get; private set; }
	public int? PublishedVersion { get; private set; }
	public bool IsDefault { get; private set; }
	public bool IsArchived { get; private set; }

	protected StudentCertificateDesignTemplate() { }

	public StudentCertificateDesignTemplate(Guid id, Guid tenantId, StudentCertificateType certificateType, Guid draftId, string name, string designJson)
		: base(id)
	{
		TenantId = tenantId;
		CertificateType = certificateType;
		SaveDraft(draftId, name, designJson);
	}

	public void SaveDraft(Guid draftId, string name, string designJson)
	{
		EnsureOpen();
		Name = name;
		NormalizedName = name.ToUpperInvariant();
		DraftId ??= draftId;
		DraftDesignJson = designJson;
	}

	public StudentCertificateDesignRevision Publish()
	{
		EnsureOpen();
		if (!DraftId.HasValue || DraftDesignJson == null)
			throw new BusinessException("Students:Records:CertificateTemplateDraftRequired");
		var revision = new StudentCertificateDesignRevision(DraftId.Value, this, (PublishedVersion ?? 0) + 1, DraftDesignJson);
		PublishedRevisionId = revision.Id;
		PublishedVersion = revision.Version;
		DraftId = null;
		DraftDesignJson = null;
		return revision;
	}

	public void SetDefault()
	{
		EnsureOpen();
		if (!PublishedRevisionId.HasValue)
			throw new BusinessException("Students:Records:CertificateTemplatePublishedRequired");
		IsDefault = true;
	}

	public void ClearDefault() => IsDefault = false;

	public void Archive()
	{
		IsDefault = false;
		IsArchived = true;
	}

	private void EnsureOpen()
	{
		if (IsArchived) throw new BusinessException("Students:Records:CertificateTemplateArchived");
	}
}
