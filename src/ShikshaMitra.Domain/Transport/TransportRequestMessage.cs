using System;
using Volo.Abp;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Transport;

/// <summary>A private, immutable message belonging to one transport request.</summary>
public class TransportRequestMessage : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
	public Guid? TenantId { get; private set; }
	public Guid AcademicYearId { get; private set; }
	public Guid StudentId { get; private set; }
	public Guid RequestId { get; private set; }
	public Guid SenderId { get; private set; }
	public Guid ClientMessageId { get; private set; }
	public string SenderName { get; private set; } = string.Empty;
	public string SenderRole { get; private set; } = string.Empty;
	public string Text { get; private set; } = string.Empty;

	private TransportRequestMessage() { }

	public TransportRequestMessage(Guid id, Guid tenantId, Guid academicYearId, Guid studentId, Guid requestId,
		Guid senderId, Guid clientMessageId, string senderName, string senderRole, string text) : base(id)
	{
		TenantId = Check.NotDefaultOrNull<Guid>(tenantId, nameof(tenantId));
		AcademicYearId = Check.NotDefaultOrNull<Guid>(academicYearId, nameof(academicYearId));
		StudentId = Check.NotDefaultOrNull<Guid>(studentId, nameof(studentId));
		RequestId = Check.NotDefaultOrNull<Guid>(requestId, nameof(requestId));
		SenderId = Check.NotDefaultOrNull<Guid>(senderId, nameof(senderId));
		ClientMessageId = Check.NotDefaultOrNull<Guid>(clientMessageId, nameof(clientMessageId));
		SenderName = Check.NotNullOrWhiteSpace(senderName, nameof(senderName), 256).Trim();
		SenderRole = senderRole is "Staff" or "Parent" or "Student" ? senderRole : throw new ArgumentException("Unknown sender role.", nameof(senderRole));
		Text = Check.NotNullOrWhiteSpace(text, nameof(text), 2000).Trim();
	}
}
