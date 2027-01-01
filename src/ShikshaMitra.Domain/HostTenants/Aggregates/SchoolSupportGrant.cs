using System;
using Volo.Abp.Domain.Entities;

namespace ShikshaMitra.HostTenants;

// Host-owned approval history. School operations always filter by the authenticated school's ID.
public class SchoolSupportGrant : BasicAggregateRoot<Guid>
{
	public Guid TargetTenantId { get; private set; }
	public Guid OperatorId { get; private set; }
	public Guid CaseId { get; private set; }
	public Guid ApprovedBy { get; private set; }
	public DateTime ApprovedAtUtc { get; private set; }
	public DateTime ExpiresAtUtc { get; private set; }
	public Guid? RevokedBy { get; private set; }
	public DateTime? RevokedAtUtc { get; private set; }

	private SchoolSupportGrant() { }

	public SchoolSupportGrant(Guid id, Guid school, Guid operatorId, Guid caseId, Guid approver, DateTime nowUtc) : base(id)
	{
		if (id == Guid.Empty || school == Guid.Empty || operatorId == Guid.Empty || caseId == Guid.Empty ||
			approver == Guid.Empty || operatorId == approver || nowUtc.Kind != DateTimeKind.Utc)
			throw new ArgumentException("Invalid support grant.");
		TargetTenantId = school;
		OperatorId = operatorId;
		CaseId = caseId;
		ApprovedBy = approver;
		ApprovedAtUtc = nowUtc;
		ExpiresAtUtc = nowUtc.AddMinutes(30);
	}

	public bool Allows(Guid actorId, DateTime nowUtc) =>
		actorId == OperatorId && RevokedAtUtc == null && ApprovedAtUtc <= nowUtc && nowUtc < ExpiresAtUtc;

	public void Revoke(Guid actorId, DateTime nowUtc)
	{
		if (actorId == Guid.Empty || actorId == OperatorId || nowUtc.Kind != DateTimeKind.Utc)
			throw new ArgumentException("Invalid support revocation.");
		if (RevokedAtUtc.HasValue) return;
		RevokedBy = actorId;
		RevokedAtUtc = nowUtc;
	}
}

public class SchoolSupportRead : Entity<Guid>
{
	public Guid GrantId { get; private set; }
	public DateTime AccessedAtUtc { get; private set; }

	private SchoolSupportRead() { }

	public SchoolSupportRead(Guid id, SchoolSupportGrant grant, Guid actorId, DateTime nowUtc) : base(id)
	{
		if (!grant.Allows(actorId, nowUtc)) throw new InvalidOperationException("Support access unavailable.");
		GrantId = grant.Id;
		AccessedAtUtc = nowUtc;
	}
}
