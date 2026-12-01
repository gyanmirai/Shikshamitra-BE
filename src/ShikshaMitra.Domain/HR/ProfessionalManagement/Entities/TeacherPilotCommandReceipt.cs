using System;

namespace ShikshaMitra.HR.ProfessionalManagement;

public class TeacherPilotCommandReceipt : TeacherPilotRecord
{
	public Guid ActorId { get; private set; }
	public Guid RequestId { get; private set; }
	public string Digest { get; private set; } = "";
	public Guid ResourceId { get; private set; }
	public int AppliedRevision { get; private set; }
	public DateTimeOffset RecordedAt { get; private set; }

	protected TeacherPilotCommandReceipt() { }
	public TeacherPilotCommandReceipt(Guid id, Guid tenantId, Guid actorId, Guid requestId, string digest,
		Guid resourceId, int appliedRevision, DateTimeOffset recordedAt) : base(id, tenantId)
	{
		ActorId = actorId;
		RequestId = requestId;
		Digest = digest;
		ResourceId = resourceId;
		AppliedRevision = appliedRevision;
		RecordedAt = recordedAt;
	}
}
