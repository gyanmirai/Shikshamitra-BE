using System;
using Volo.Abp;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Transport;

public class TransportZoneArea : FullAuditedAggregateRoot<Guid>, IMultiTenant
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
	public string? Description { get; private set; }
	public bool IsActive { get; private set; }

	private TransportZoneArea()
	{
	}

	public TransportZoneArea(
		Guid id,
		Guid? tenantId,
		Guid academicMediumId,
		string name,
		string? description,
		bool isActive = true) : base(id)
	{
		TenantId = tenantId;
		AcademicMediumId = academicMediumId;
		UpdateDetails(name, description, isActive);
	}

	public void UpdateDetails(string name, string? description, bool isActive)
	{
		Name = Check.NotNullOrWhiteSpace(name, nameof(name)).Trim();
		Description = NormalizeNullable(description);
		IsActive = isActive;
	}

	private static string? NormalizeNullable(string? value) =>
		string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
