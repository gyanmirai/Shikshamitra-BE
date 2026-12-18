using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;

namespace ShikshaMitra.Transport;

public class TransportRouteStopPricingReader(
	IRepository<TransportRouteStopPrice, Guid> prices,
	IRepository<TransportFareStopDistance, Guid> distances,
	IAsyncQueryableExecuter executor) : ITransientDependency
{
	public async Task<TransportRouteStopPrice?> ResolvePriceAsync(Guid academicYearId, Guid routeId, Guid stopId,
		DateOnly effectiveDate)
	{
		var query = await RoutePricesAsync(academicYearId, routeId);
		return await executor.FirstOrDefaultAsync(query
			.Where(price => price.StopId == stopId && price.EffectiveFrom <= effectiveDate)
			.OrderByDescending(price => price.RouteId == TransportRouteStopPrice.SharedRouteScope)
			.ThenByDescending(price => price.EffectiveFrom));
	}

	public async Task<decimal?> ResolveAmountAsync(Guid academicYearId, Guid routeId, Guid stopId, DateOnly effectiveDate) =>
		(await ResolvePriceAsync(academicYearId, routeId, stopId, effectiveDate))?.Amount;

	public async Task<decimal?> ResolveDistanceAsync(Guid academicYearId, Guid routeId, Guid stopId) =>
		(await GetDistanceAsync(academicYearId, routeId, stopId))?.DistanceKm;

	public Task<TransportFareStopDistance?> GetDistanceAsync(Guid academicYearId, Guid routeId, Guid stopId) =>
		distances.FirstOrDefaultAsync(distance => distance.AcademicYearId == academicYearId && distance.RouteId == routeId
			&& distance.StopId == stopId && distance.Service == TransportFareService.Pickup);

	public async Task<HashSet<Guid>> GetStopsWithDistanceAsync(Guid academicYearId, Guid routeId)
	{
		var query = await distances.GetQueryableAsync();
		var stopIds = await executor.ToListAsync(query.Where(distance => distance.AcademicYearId == academicYearId
			&& distance.RouteId == routeId && distance.Service == TransportFareService.Pickup)
			.Select(distance => distance.StopId));
		return stopIds.ToHashSet();
	}

	public async Task<Dictionary<Guid, TransportRouteStopPrice>> GetLatestPricesAsync(Guid academicYearId, Guid routeId,
		IReadOnlyCollection<Guid> stopIds, DateOnly? through = null)
	{
		var ids = stopIds.ToArray();
		var query = (await RoutePricesAsync(academicYearId, routeId)).Where(price => Enumerable.Contains(ids, price.StopId));
		if (through.HasValue)
			query = query.Where(price => price.EffectiveFrom <= through.Value);

		var rows = await executor.ToListAsync(query
			.OrderByDescending(price => price.RouteId == TransportRouteStopPrice.SharedRouteScope)
			.ThenByDescending(price => price.EffectiveFrom));
		return rows.DistinctBy(price => price.StopId).ToDictionary(price => price.StopId);
	}

	public Task<Dictionary<Guid, TransportRouteStopPrice>> GetLatestSharedPricesAsync(Guid academicYearId, Guid[] stopIds) =>
		GetLatestPricesAsync(academicYearId, TransportRouteStopPrice.SharedRouteScope, stopIds);

	public async Task<Dictionary<(Guid, Guid), TransportRouteStopPrice>> GetPricesForRoutesAsync(
		Guid academicYearId, Guid[] routeIds, Guid[] stopIds, DateOnly date)
	{
		var query = await prices.GetQueryableAsync();
		var rows = await executor.ToListAsync(query.Where(price => price.AcademicYearId == academicYearId &&
				(Enumerable.Contains(routeIds, price.RouteId) || price.RouteId == TransportRouteStopPrice.SharedRouteScope) &&
				Enumerable.Contains(stopIds, price.StopId) &&
				price.EffectiveFrom <= date)
			.OrderByDescending(price => price.EffectiveFrom));
		var result = rows.Where(price => !price.IsSharedStopFare).DistinctBy(price => (price.RouteId, price.StopId))
			.ToDictionary(price => (price.RouteId, price.StopId));
		foreach (var price in rows.Where(price => price.IsSharedStopFare).DistinctBy(price => price.StopId))
			foreach (var routeId in routeIds)
				result[(routeId, price.StopId)] = price;
		return result;
	}

	public async Task<Dictionary<(Guid, Guid), decimal>> GetDistancesForRoutesAsync(
		Guid academicYearId, Guid[] routeIds, Guid[] stopIds)
	{
		var query = await distances.GetQueryableAsync();
		var rows = await executor.ToListAsync(query.Where(distance => distance.AcademicYearId == academicYearId &&
				Enumerable.Contains(routeIds, distance.RouteId) && Enumerable.Contains(stopIds, distance.StopId) &&
				distance.Service == TransportFareService.Pickup)
			.Select(distance => new { distance.RouteId, distance.StopId, distance.DistanceKm }));
		return rows.ToDictionary(distance => (distance.RouteId, distance.StopId), distance => distance.DistanceKm);
	}

	private async Task<IQueryable<TransportRouteStopPrice>> RoutePricesAsync(Guid academicYearId, Guid routeId) =>
		(await prices.GetQueryableAsync()).Where(price => price.AcademicYearId == academicYearId &&
			(price.RouteId == routeId || price.RouteId == TransportRouteStopPrice.SharedRouteScope));
}
