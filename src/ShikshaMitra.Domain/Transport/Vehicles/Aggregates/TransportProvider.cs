using System;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Transport;

public class TransportProvider : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
	public const int MaxNameLength = 100;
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
	public string NormalizedName { get; private set; } = string.Empty;

	private TransportProvider()
	{
	}

	public TransportProvider(Guid id, Guid? tenantId, Guid academicMediumId, string name) : base(id)
	{
		TenantId = tenantId;
		AcademicMediumId = academicMediumId;
		Name = CollapseWhitespace(name);
		NormalizedName = NormalizeName(Name);
	}

	public static string NormalizeName(string name) => CollapseWhitespace(name).ToUpperInvariant();

	private static string CollapseWhitespace(string name) => string.Join(' ', name.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
