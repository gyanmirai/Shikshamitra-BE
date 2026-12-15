using System;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Transport;

public class TransportRouteStopPrice : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
	public Guid? TenantId { get; private set; }
	public Guid AcademicYearId { get; private set; }
	public Guid RouteId { get; private set; }
	public Guid StopId { get; private set; }
	public DateOnly EffectiveFrom { get; private set; }
	public decimal? Amount { get; private set; }

	private TransportRouteStopPrice() { }

	public TransportRouteStopPrice(Guid id, Guid tenantId, Guid academicYearId, Guid routeId, Guid stopId,
		DateOnly effectiveFrom, decimal? amount) : base(id)
	{
		if (amount.HasValue)
			TransportFarePrice.ValidateNumber(amount, 0, TransportFarePrice.MaxMoney, "amount");

		TenantId = tenantId;
		AcademicYearId = academicYearId;
		RouteId = routeId;
		StopId = stopId;
		EffectiveFrom = effectiveFrom;
		Amount = amount;
	}
}
