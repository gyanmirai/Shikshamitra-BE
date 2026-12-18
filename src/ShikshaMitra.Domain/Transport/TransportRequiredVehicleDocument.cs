using System;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Transport;

public class TransportRequiredVehicleDocument : FullAuditedAggregateRoot<Guid>, IMultiTenant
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
	public string Name { get; private set; } = string.Empty;
	public int MaxSizeMb { get; private set; }
	public string AcceptedFormatsCsv { get; private set; } = string.Empty;
	public bool IsRequired { get; private set; }
	public bool IsActive { get; private set; }

	private TransportRequiredVehicleDocument()
	{
	}

	public TransportRequiredVehicleDocument(
		Guid id,
		Guid? tenantId,
		Guid academicMediumId,
		string name,
		int maxSizeMb,
		string acceptedFormatsCsv,
		bool isActive = true) : base(id)
	{
		TenantId = tenantId;
		AcademicMediumId = academicMediumId;
		UpdateDetails(name, maxSizeMb, acceptedFormatsCsv, isActive);
	}

	public void UpdateDetails(
		string name,
		int maxSizeMb,
		string acceptedFormatsCsv,
		bool isActive)
	{
		Name = name.Trim();
		MaxSizeMb = maxSizeMb;
		AcceptedFormatsCsv = acceptedFormatsCsv.Trim();
		IsRequired = false;
		IsActive = isActive;
	}
}
