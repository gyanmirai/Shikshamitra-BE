using System;
using Volo.Abp;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Transport;

public class TransportRouteStopPrice : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
	// Route IDs are generated nonempty. The reserved ID is a stop fare shared by all routes.
	public static readonly Guid SharedRouteScope = Guid.Empty;

	public Guid? TenantId { get; private set; }
	public Guid AcademicYearId { get; private set; }
	public Guid RouteId { get; private set; }
	public Guid StopId { get; private set; }
	public DateOnly EffectiveFrom { get; private set; }
	public decimal? Amount { get; private set; }
	public bool IsSharedStopFare => RouteId == SharedRouteScope;

	private TransportRouteStopPrice() { }

	public TransportRouteStopPrice(Guid id, Guid tenantId, Guid academicYearId, Guid routeId, Guid stopId,
		DateOnly effectiveFrom, decimal? amount) : this(id, tenantId, academicYearId, stopId, effectiveFrom, amount)
	{
		if (routeId == SharedRouteScope)
			throw new BusinessException(TransportFareRuleErrorCodes.InvalidRouteStop);
		RouteId = routeId;
	}

	public static TransportRouteStopPrice CreateShared(Guid id, Guid tenantId, Guid academicYearId, Guid stopId,
		DateOnly effectiveFrom, decimal amount) =>
		new(id, tenantId, academicYearId, stopId, effectiveFrom, amount) { RouteId = SharedRouteScope };

	private TransportRouteStopPrice(Guid id, Guid tenantId, Guid academicYearId, Guid stopId,
		DateOnly effectiveFrom, decimal? amount) : base(id)
	{
		if (amount.HasValue)
			TransportFarePrice.ValidateNumber(amount, 0, TransportFarePrice.MaxMoney, "amount");

		TenantId = tenantId;
		AcademicYearId = academicYearId;
		StopId = stopId;
		EffectiveFrom = effectiveFrom;
		Amount = amount;
	}
}
