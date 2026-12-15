using System;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Transport;

public class TransportFareRoutePeriod : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
	public Guid? TenantId { get; private set; }
	public Guid AcademicYearId { get; private set; }
	public Guid AcademicMediumId { get; private set; }
	public Guid RouteId { get; private set; }
	public TransportFeeFrequency FarePeriod { get; private set; }

	private TransportFareRoutePeriod() { }

	public TransportFareRoutePeriod(Guid id, Guid tenantId, Guid academicYearId, Guid academicMediumId,
		Guid routeId, TransportFeeFrequency farePeriod) : base(id)
	{
		TenantId = tenantId;
		AcademicYearId = academicYearId;
		AcademicMediumId = academicMediumId;
		RouteId = routeId;
		SetPeriod(farePeriod);
	}

	public void SetPeriod(TransportFeeFrequency farePeriod) => FarePeriod = farePeriod;
}
