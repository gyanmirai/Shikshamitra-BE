using System;
using Volo.Abp.Domain.Entities;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.HR.Employees;

public sealed class StaffDocumentVersion : Entity<Guid>, IMultiTenant
{
	public Guid? TenantId { get; private set; }
	public Guid EmployeeId { get; private set; }
	public Guid DocumentId { get; private set; }
	public Guid? DocumentSettingId { get; private set; }
	public string FileName { get; private set; } = null!;
	public string ContentType { get; private set; } = null!;
	public long Size { get; private set; }
	public string BlobName { get; private set; } = null!;
	public DateTime RecordedAt { get; private set; }

	private StaffDocumentVersion() { }

	public StaffDocumentVersion(Guid id, EmployeeDocument document, DateTime recordedAt)
		: base(id)
	{
		TenantId = document.TenantId;
		EmployeeId = document.EmployeeId;
		DocumentId = document.Id;
		DocumentSettingId = document.DocumentNameId;
		FileName = document.DocumentName;
		ContentType = document.ContentType;
		Size = document.Size;
		BlobName = document.BlobName;
		RecordedAt = recordedAt;
	}
}
