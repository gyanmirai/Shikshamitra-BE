using System;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Transport;

public class TransportScheduledTripStop : FullAuditedEntity<Guid>, IMultiTenant
{
	public Guid? TenantId { get; private set; }
	public Guid ScheduledTripId { get; private set; }
	public Guid StopId { get; private set; }
	public int Order { get; private set; }
	public TimeOnly? ArrivalTime { get; private set; }
	public TimeOnly? DepartureTime { get; private set; }

	private TransportScheduledTripStop() { }

	public TransportScheduledTripStop(
		Guid id, Guid? tenantId, Guid scheduledTripId, Guid stopId, int order, TimeOnly? arrivalTime, TimeOnly? departureTime) : base(id)
	{
		TenantId = tenantId;
		ScheduledTripId = scheduledTripId;
		StopId = stopId;
		Order = order;
		ArrivalTime = arrivalTime;
		DepartureTime = departureTime;
	}
}
