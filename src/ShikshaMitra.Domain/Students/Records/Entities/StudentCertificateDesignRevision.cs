using System;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Students.Records;

public class StudentCertificateDesignRevision : CreationAuditedEntity<Guid>, IMultiTenant
{
	public Guid? TenantId { get; private set; }
	public Guid TemplateId { get; private set; }
	public int Version { get; private set; }
	public string Name { get; private set; } = string.Empty;
	public string DesignJson { get; private set; } = string.Empty;

	protected StudentCertificateDesignRevision() { }

	internal StudentCertificateDesignRevision(Guid id, StudentCertificateDesignTemplate template, int version, string designJson)
		: base(id)
	{
		TenantId = template.TenantId;
		TemplateId = template.Id;
		Version = version;
		Name = template.Name;
		DesignJson = designJson;
	}
}
