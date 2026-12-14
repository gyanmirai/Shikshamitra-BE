using System;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Transport;

public class TransportFareStopDistance : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
	public Guid? TenantId { get; private set; }
	public Guid AcademicYearId { get; private set; }
	public Guid AcademicMediumId { get; private set; }
	public Guid RouteId { get; private set; }
	public Guid StopId { get; private set; }
	public TransportFareService Service { get; private set; }
	public decimal DistanceKm { get; private set; }
	public TransportFareDistanceSource Source { get; private set; }

	private TransportFareStopDistance() { }

	public TransportFareStopDistance(Guid id, Guid tenantId, Guid yearId, Guid mediumId, Guid routeId, Guid stopId,
		TransportFareService service, decimal distanceKm, TransportFareDistanceSource source) : base(id)
	{
		TenantId = tenantId;
		AcademicYearId = yearId;
		AcademicMediumId = mediumId;
		RouteId = routeId;
		StopId = stopId;
		Service = service;
		UpdateDistance(distanceKm, source);
	}

	public void UpdateDistance(decimal distanceKm, TransportFareDistanceSource source)
	{
		TransportFarePrice.ValidateNumber(distanceKm, 0, TransportFarePrice.MaxDistance, "distanceKm");
		DistanceKm = distanceKm;
		Source = source;
	}
}
