using System;
using Volo.Abp.Domain.Entities.Auditing;

namespace ShikshaMitra.HostTenants;

public class TenantHrAvailabilityChange : CreationAuditedAggregateRoot<Guid>
{
	public Guid TargetTenantId { get; private set; }
	public bool PreviousIsAvailable { get; private set; }
	public bool IsAvailable { get; private set; }
	public bool PreviousIsOverride { get; private set; }
	public bool IsOverride { get; private set; }
	public Guid PreviousRevision { get; private set; }
	public Guid Revision { get; private set; }
	public string Reason { get; private set; } = null!;

	private TenantHrAvailabilityChange() { }

	public TenantHrAvailabilityChange(Guid id, Guid targetTenantId, Guid actorId, bool previousIsAvailable,
		Guid previousRevision, bool isAvailable, Guid revision, string reason) : base(id)
	{
		TargetTenantId = targetTenantId;
		CreatorId = actorId;
		PreviousIsAvailable = previousIsAvailable;
		PreviousRevision = previousRevision;
		PreviousIsOverride = previousRevision != Guid.Empty;
		IsAvailable = isAvailable;
		Revision = revision;
		IsOverride = true;
		Reason = reason;
	}
}
