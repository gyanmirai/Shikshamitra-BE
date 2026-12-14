using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Volo.Abp;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Transport;

public record TransportFareTarget(TransportFareService Service, Guid? RouteId = null, Guid? StopId = null,
	Guid? PickupRouteId = null, Guid? DropRouteId = null)
{
	// Route and distance rules share one target because a route has one base price per direction.
	public string Key => $"{Service}/{RouteId:N}/{StopId:N}/{PickupRouteId:N}/{DropRouteId:N}";
}

public record TransportFareBand(decimal FromKm, decimal ToKm, decimal Amount);

public record TransportFarePrice(TransportFareMethod Method, decimal? Amount, TransportFareDistanceMethod? DistanceMethod,
	decimal? RatePerKm, IReadOnlyList<TransportFareBand> Bands)
{
	public const decimal MaxMoney = 99999999.99m;
	public const decimal MaxDistance = 9999.99m;

	public IReadOnlyList<TransportFareBand> ValidateBands()
	{
		if (Method != TransportFareMethod.ByDistance)
		{
			if (DistanceMethod.HasValue || RatePerKm.HasValue || Bands.Count != 0)
				throw Invalid("distanceMethod");
			ValidateNumber(Amount, 0, MaxMoney, "amount");
			return [];
		}

		if (Amount.HasValue)
			throw Invalid("amount");
		if (DistanceMethod == TransportFareDistanceMethod.PerKm && Bands.Count == 0)
		{
			ValidateNumber(RatePerKm, 0.01m, MaxMoney, "ratePerKm");
			return [];
		}
		if (DistanceMethod != TransportFareDistanceMethod.Bands || RatePerKm.HasValue || Bands.Count is 0 or > 100)
			throw Invalid("bands");

		var sorted = Bands.OrderBy(b => b.FromKm).ToArray();
		for (var index = 0; index < sorted.Length; index++)
		{
			var band = sorted[index];
			ValidateNumber(band.FromKm, 0, MaxDistance, "bands");
			ValidateNumber(band.ToKm, band.FromKm + 0.01m, MaxDistance, "bands");
			ValidateNumber(band.Amount, 0, MaxMoney, "bands");
			if (index > 0 && band.FromKm < sorted[index - 1].ToKm)
				throw new BusinessException(TransportFareRuleErrorCodes.BandOverlap).WithData("Field", "bands");
		}
		return sorted;
	}

	public static void ValidateNumber(decimal? value, decimal minimum, decimal maximum, string field)
	{
		if (!value.HasValue || value < minimum || value > maximum || decimal.Round(value.Value, 2) != value.Value)
			throw Invalid(field);
	}

	private static BusinessException Invalid(string field) =>
		new BusinessException(TransportFareRuleErrorCodes.Invalid).WithData("Field", field);
}

public class TransportFareRule : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
	public Guid? TenantId { get; private set; }
	public Guid AcademicYearId { get; private set; }
	public Guid? AcademicMediumId { get; private set; }
	public string TargetKey { get; private set; } = string.Empty;
	public TransportFareService Service { get; private set; }
	public TransportFareMethod Method { get; private set; }
	public Guid? RouteId { get; private set; }
	public Guid? StopId { get; private set; }
	public Guid? PickupRouteId { get; private set; }
	public Guid? DropRouteId { get; private set; }
	public DateOnly EffectiveFrom { get; private set; }
	public decimal? Amount { get; private set; }
	public TransportFareDistanceMethod? DistanceMethod { get; private set; }
	public decimal? RatePerKm { get; private set; }
	public string BandData { get; private set; } = "[]";

	private TransportFareRule() { }

	public TransportFareRule(Guid id, Guid tenantId, Guid yearId, Guid? mediumId, TransportFareTarget target,
		DateOnly effectiveFrom, TransportFarePrice price) : base(id)
	{
		TenantId = tenantId;
		AcademicYearId = yearId;
		AcademicMediumId = mediumId;
		TargetKey = target.Key;
		Service = target.Service;
		RouteId = target.RouteId;
		StopId = target.StopId;
		PickupRouteId = target.PickupRouteId;
		DropRouteId = target.DropRouteId;
		Reschedule(effectiveFrom, price);
	}

	public void Reschedule(DateOnly effectiveFrom, TransportFarePrice price)
	{
		BandData = JsonSerializer.Serialize(price.ValidateBands());
		EffectiveFrom = effectiveFrom;
		Method = price.Method;
		Amount = price.Amount;
		DistanceMethod = price.DistanceMethod;
		RatePerKm = price.RatePerKm;
	}

	public IReadOnlyList<TransportFareBand> GetBands() => JsonSerializer.Deserialize<TransportFareBand[]>(BandData) ?? [];
}
