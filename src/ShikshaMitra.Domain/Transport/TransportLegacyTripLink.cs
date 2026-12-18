using System;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Transport;

public class TransportLegacyTripLink : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
	public Guid? TenantId { get; private set; }
	public Guid AcademicMediumId { get; private set; }
	public Guid? AcademicYearId { get; private set; }

	public void SetAcademicYear(Guid academicYearId)
	{
		if (academicYearId == Guid.Empty || (AcademicYearId.HasValue && AcademicYearId != academicYearId))
			throw new ArgumentException("The academic year is invalid or has already been assigned.", nameof(academicYearId));
		AcademicYearId = academicYearId;
	}
	public Guid AssignmentId { get; private set; }
	public Guid ScheduledTripId { get; private set; }
	public string Direction { get; private set; } = string.Empty;
	public bool Reviewed { get; private set; }

	private TransportLegacyTripLink()
	{
	}

	public TransportLegacyTripLink(
		Guid id, Guid tenantId, Guid academicMediumId, Guid assignmentId, Guid scheduledTripId, string direction,
		bool reviewed = false) : base(id)
	{
		TenantId = tenantId;
		AcademicMediumId = academicMediumId;
		AssignmentId = assignmentId;
		ScheduledTripId = scheduledTripId;
		Direction = direction;
		Reviewed = reviewed;
	}

	public void ConfirmReview() => Reviewed = true;
}
