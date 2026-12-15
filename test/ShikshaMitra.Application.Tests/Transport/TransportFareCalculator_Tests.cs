using System;
using System.Collections.Generic;
using System.Linq;
using Shouldly;
using Volo.Abp;
using Xunit;

namespace ShikshaMitra.Transport;

public class TransportFareCalculator_Tests
{
	private static readonly Guid Tenant = Guid.NewGuid();
	private static readonly Guid Year = Guid.NewGuid();
	private static readonly Guid Medium = Guid.NewGuid();
	private static readonly Guid PickupRoute = Guid.NewGuid();
	private static readonly Guid DropRoute = Guid.NewGuid();
	private static readonly Guid PickupStop = Guid.NewGuid();
	private static readonly Guid DropStop = Guid.NewGuid();
	private static readonly DateOnly January = new(2027, 1, 1);
	private static readonly DateOnly February = new(2027, 2, 1);

	[Fact]
	public void Should_Apply_Stop_Override_And_Respect_Rule_Date()
	{
		var rates = new[] {
			Rule(TransportFareMethod.SchoolFixed, TransportFareService.Pickup, 900),
			Rule(TransportFareMethod.ByRoute, TransportFareService.Pickup, 1000, PickupRoute),
			Rule(TransportFareMethod.ByStop, TransportFareService.Pickup, 1200, PickupRoute, PickupStop, effectiveFrom: February)
		};
		Preview(rates, February.AddDays(-1))[0].Amount.ShouldBe(1000m);
		Preview(rates, February)[0].Amount.ShouldBe(1200m);
	}

	[Fact]
	public void Should_Apply_School_Fixed_Only_When_There_Is_No_Matching_Route_Or_Stop()
	{
		Preview([
			Rule(TransportFareMethod.SchoolFixed, TransportFareService.Pickup, 900),
			Rule(TransportFareMethod.ByRoute, TransportFareService.Pickup, 1500, DropRoute)
		], January)[0].Amount.ShouldBe(900m);
	}

	[Fact]
	public void Should_Apply_Combined_Pair_Before_School_Both_Then_Sum()
	{
		var rates = new List<TransportFareRule> {
			Rule(TransportFareMethod.ByRoute, TransportFareService.Pickup, 800, PickupRoute),
			Rule(TransportFareMethod.ByRoute, TransportFareService.Drop, 900, DropRoute)
		};
		Preview(rates, January, both: true).Last().Amount.ShouldBe(1700m);
		rates.Add(Rule(TransportFareMethod.SchoolFixed, TransportFareService.Both, 1500));
		Preview(rates, January, both: true).Last().Amount.ShouldBe(1500m);
		rates.Add(Rule(TransportFareMethod.CombinedRouteFare, TransportFareService.Both, 1450,
			pickupRouteId: PickupRoute, dropRouteId: DropRoute));
		Preview(rates, January, both: true).Last().Amount.ShouldBe(1450m);
	}

	[Fact]
	public void Should_Leave_Combined_Amount_Blank_If_One_Fare_Missing()
	{
		var items = Preview([Rule(TransportFareMethod.ByRoute, TransportFareService.Pickup, 800, PickupRoute)], January, both: true);
		items[0].Amount.ShouldBe(800m);
		items[1].Message.ShouldBe("No fare configured");
		items[1].Amount.ShouldBeNull();
		items[2].Amount.ShouldBeNull();
	}

	[Fact]
	public void Should_Match_Combined_Route_Pair_In_Departure_Direction()
	{
		var items = Preview([
			Rule(TransportFareMethod.CombinedRouteFare, TransportFareService.Both, 1450,
				pickupRouteId: DropRoute, dropRouteId: PickupRoute),
			Rule(TransportFareMethod.SchoolFixed, TransportFareService.Both, 1500)
		], January, both: true);
		items[0].Amount.ShouldBeNull();
		items[1].Amount.ShouldBeNull();
		items[2].Amount.ShouldBe(1500m);
	}

	[Fact]
	public void Should_Require_From_Route_Stop_Distance_Without_Falling_Back_To_School_Fare()
	{
		var rates = new[] {
			Rule(TransportFareMethod.ByDistance, TransportFareService.Pickup, null, PickupRoute,
				distanceMethod: TransportFareDistanceMethod.PerKm, ratePerKm: 100),
			Rule(TransportFareMethod.SchoolFixed, TransportFareService.Pickup, 900)
		};
		var missing = Preview(rates, January)[0];
		missing.Amount.ShouldBeNull();
		missing.Message.ShouldBe("Add distance for this stop");
		Preview(rates, January, pickupDistance: 8.45m)[0].Amount.ShouldBe(845m);
	}

	[Fact]
	public void Should_Use_Only_One_Distance_Band_At_A_Shared_Boundary()
	{
		var rule = Rule(TransportFareMethod.ByDistance, TransportFareService.Pickup, null, PickupRoute,
			distanceMethod: TransportFareDistanceMethod.Bands,
			bands: [new(0, 5, 700), new(5, 10, 950)]);
		Preview([rule], January, pickupDistance: 5m)[0].Amount.ShouldBe(950m);
		Preview([rule], January, pickupDistance: 11m)[0].Message.ShouldBe("No distance band configured");
	}

	[Fact]
	public void Should_Reject_Overlapping_Bands_Before_Defining_A_Distance_Rule()
	{
		Should.Throw<BusinessException>(() => Rule(TransportFareMethod.ByDistance, TransportFareService.Pickup,
			null, PickupRoute, distanceMethod: TransportFareDistanceMethod.Bands, bands: [new(0, 5, 700), new(4, 10, 950)]))
			.Code.ShouldBe(TransportFareRuleErrorCodes.BandOverlap);
	}

	private static IReadOnlyList<TransportFareQuote> Preview(IEnumerable<TransportFareRule> rules, DateOnly date,
		bool both = false, decimal? pickupDistance = null) =>
		TransportFareCalculator.Calculate(rules, date, both ? TransportFareService.Both : TransportFareService.Pickup,
			new TransportFareLeg(PickupRoute, PickupStop, pickupDistance),
			both ? new TransportFareLeg(DropRoute, DropStop, null) : null);

	private static TransportFareRule Rule(TransportFareMethod method, TransportFareService service, decimal? amount,
		Guid? routeId = null, Guid? stopId = null, DateOnly? effectiveFrom = null, Guid? pickupRouteId = null,
		Guid? dropRouteId = null, TransportFareDistanceMethod? distanceMethod = null, decimal? ratePerKm = null,
		IReadOnlyList<TransportFareBand>? bands = null) =>
		new(Guid.NewGuid(), Tenant, Year, method == TransportFareMethod.SchoolFixed ? null : Medium,
			new TransportFareTarget(service, routeId, stopId, pickupRouteId, dropRouteId),
			effectiveFrom ?? January, new TransportFarePrice(method, amount, distanceMethod, ratePerKm, bands ?? []));
}
