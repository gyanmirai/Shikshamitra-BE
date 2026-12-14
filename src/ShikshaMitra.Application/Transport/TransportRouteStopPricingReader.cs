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
			.OrderByDescending(price => price.EffectiveFrom));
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

		var rows = await executor.ToListAsync(query.OrderByDescending(price => price.EffectiveFrom));
		return rows.DistinctBy(price => price.StopId).ToDictionary(price => price.StopId);
	}

	private async Task<IQueryable<TransportRouteStopPrice>> RoutePricesAsync(Guid academicYearId, Guid routeId) =>
		(await prices.GetQueryableAsync()).Where(price => price.AcademicYearId == academicYearId && price.RouteId == routeId);
}
