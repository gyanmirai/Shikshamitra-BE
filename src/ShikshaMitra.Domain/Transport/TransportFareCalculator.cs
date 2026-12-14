using System;
using System.Collections.Generic;
using System.Linq;

namespace ShikshaMitra.Transport;

public record TransportFareLeg(Guid RouteId, Guid StopId, decimal? DistanceKm);

public record TransportFareQuote(TransportFareService Service, decimal? Amount = null, TransportFareMethod? Method = null,
	DateOnly? EffectiveFrom = null, decimal? DistanceKm = null, decimal? RatePerKm = null,
	TransportFareBand? Band = null, string? Message = null, string? Calculation = null);

public static class TransportFareCalculator
{
	public static IReadOnlyList<TransportFareQuote> Calculate(IEnumerable<TransportFareRule> rules, DateOnly fareDate,
		TransportFareService service, TransportFareLeg? pickup, TransportFareLeg? drop)
	{
		var available = rules.Where(rule => rule.EffectiveFrom <= fareDate)
			.OrderByDescending(rule => rule.EffectiveFrom).ToArray();
		if (service == TransportFareService.Pickup)
			return [QuoteLeg(available, service, pickup!)];
		if (service == TransportFareService.Drop)
			return [QuoteLeg(available, service, drop!)];

		var pickupFare = QuoteLeg(available, TransportFareService.Pickup, pickup!);
		var dropFare = QuoteLeg(available, TransportFareService.Drop, drop!);
		var both = available.Where(rule => rule.Service == TransportFareService.Both).ToArray();
		var combined = both.FirstOrDefault(rule => rule.Method == TransportFareMethod.CombinedRouteFare &&
			rule.PickupRouteId == pickup!.RouteId && rule.DropRouteId == drop!.RouteId)
			?? both.FirstOrDefault(rule => rule.Method == TransportFareMethod.SchoolFixed);
		if (combined != null)
			return [pickupFare, dropFare, FromRule(combined, combined.Amount)];
		return [pickupFare, dropFare, new(TransportFareService.Both, pickupFare.Amount + dropFare.Amount,
			Calculation: pickupFare.Amount.HasValue && dropFare.Amount.HasValue ? "Pickup + Drop" : null)];
	}

	private static TransportFareQuote QuoteLeg(IEnumerable<TransportFareRule> rules, TransportFareService service,
		TransportFareLeg leg)
	{
		var available = rules.Where(rule => rule.Service == service).ToArray();
		var rule = available.FirstOrDefault(candidate => candidate.RouteId == leg.RouteId && candidate.StopId == leg.StopId)
			?? available.FirstOrDefault(candidate => candidate.RouteId == leg.RouteId && !candidate.StopId.HasValue)
			?? available.FirstOrDefault(candidate => candidate.Method == TransportFareMethod.SchoolFixed);
		if (rule == null)
			return new TransportFareQuote(service, Message: "No fare configured");
		if (rule.Method != TransportFareMethod.ByDistance)
			return FromRule(rule, rule.Amount);
		if (!leg.DistanceKm.HasValue)
			return FromRule(rule, null) with { Message = "Add distance for this stop" };
		if (rule.DistanceMethod == TransportFareDistanceMethod.PerKm)
			return FromRule(rule, decimal.Round(leg.DistanceKm.Value * rule.RatePerKm!.Value, 2,
				MidpointRounding.AwayFromZero)) with { DistanceKm = leg.DistanceKm, RatePerKm = rule.RatePerKm };

		var band = rule.GetBands().FirstOrDefault(band => band.FromKm <= leg.DistanceKm && leg.DistanceKm < band.ToKm);
		return FromRule(rule, band?.Amount) with {
			DistanceKm = leg.DistanceKm, Band = band, Message = band == null ? "No distance band configured" : null
		};
	}

	private static TransportFareQuote FromRule(TransportFareRule rule, decimal? amount) =>
		new(rule.Service, amount, rule.Method, rule.EffectiveFrom);
}
