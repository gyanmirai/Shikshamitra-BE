using System;
using Volo.Abp.Domain.Entities;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Communication;

public class SchoolSchedule : Entity<Guid>, IMultiTenant
{
	public Guid? TenantId { get; private set; }
	public Guid AcademicYearId { get; private set; }
	public Guid OrganizerId { get; private set; }
	public DateTimeOffset CreatedAt { get; private set; }
	public string Version { get; private set; } = Guid.NewGuid().ToString("N");
	public bool Scheduled { get; private set; }
	public Guid[] InviteeUserIds { get; private set; } = [];
	public Guid[] CoOrganizerIds { get; private set; } = [];
	public string Details { get; private set; } = "{}";

	protected SchoolSchedule() { }

	public SchoolSchedule(Guid id, Guid? tenantId, Guid academicYearId, Guid organizerId, DateTimeOffset createdAt) : base(id)
	{
		TenantId = tenantId;
		AcademicYearId = academicYearId;
		OrganizerId = organizerId;
		CreatedAt = createdAt;
	}

	public void Save(string details, bool scheduled, Guid[] inviteeUserIds, Guid[] coOrganizerIds)
	{
		Details = details;
		Scheduled = scheduled;
		InviteeUserIds = inviteeUserIds;
		CoOrganizerIds = coOrganizerIds;
		Version = Guid.NewGuid().ToString("N");
	}

	// Delivery workers serialize with schedule mutations and do not change the editable form version.
	public void SaveDeliveryDetails(string details) => Details = details;
}
