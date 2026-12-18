using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Guids;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Transport;

public class TransportRouteStopPricingWriter(
	TransportRoutePricingScope access,
	TransportPricingModelReader pricingModel,
	TransportRouteStopPricingReader reader,
	IRepository<TransportRouteStopPrice, Guid> prices,
	IRepository<TransportFareStopDistance, Guid> distances,
	ITransportSettingsDependencyLock dependencyLock,
	ICurrentTenant tenant,
	IGuidGenerator guidGenerator) : ITransientDependency
{
	public async Task SaveStopPricesAsync(Guid academicMediumId, Guid routeId, List<TransportRouteStopInputDto> stops)
	{
		var entries = stops.Where(stop => stop.Pricing != null).ToArray();
		if (entries.Length == 0)
			return;

		var yearId = await access.FindAcademicYearIdAsync(academicMediumId)
			?? throw new BusinessException(TransportFareRuleErrorCodes.Invalid).WithData("Field", "academicYearId");
		var year = await access.EnsureScopeAsync(yearId, academicMediumId, nameof(SaveStopPricesAsync), writing: true);

		await dependencyLock.AcquireAsync();
		var today = await pricingModel.GetSchoolDateAsync(DateTime.UtcNow);
		var model = await pricingModel.GetConfiguredVersionAsync(yearId, today);
		if (model?.Model != nameof(TransportPricingModelType.StopBased))
			throw new BusinessException(TransportFareRuleErrorCodes.Invalid).WithData("Field", "pricingModel");
		var start = model.EffectiveFrom;
		var end = DateOnly.FromDateTime(year.EndDate);
		var latestPrices = await reader.GetLatestPricesAsync(yearId, routeId, entries.Select(stop => stop.StopId).ToArray());

		foreach (var stop in entries)
		{
			var price = stop.Pricing!;
			if (latestPrices.TryGetValue(stop.StopId, out var latest) && latest.IsSharedStopFare)
				throw new BusinessException(TransportFareRuleErrorCodes.SharedStopFare).WithData("StopId", stop.StopId);
			var existing = await prices.FirstOrDefaultAsync(item => item.AcademicYearId == yearId
				&& item.RouteId == routeId && item.StopId == stop.StopId && item.EffectiveFrom == price.EffectiveFrom);
			if (existing != null && existing.Amount == price.Amount)
				continue;

			if (price.EffectiveFrom < start || price.EffectiveFrom > end || price.EffectiveFrom < today)
				throw new BusinessException(TransportFareRuleErrorCodes.VersionRequired).WithData("Field", "effectiveFrom");
			if (existing != null)
				throw new BusinessException(TransportFareRuleErrorCodes.Conflict).WithData("StopId", stop.StopId);
			if (latest != null
				&& (price.EffectiveFrom <= today || price.EffectiveFrom <= latest.EffectiveFrom))
				throw new BusinessException(TransportFareRuleErrorCodes.VersionRequired).WithData("Field", "effectiveFrom");

			await prices.InsertAsync(new TransportRouteStopPrice(guidGenerator.Create(), tenant.Id!.Value,
				yearId, routeId, stop.StopId, price.EffectiveFrom, price.Amount));
		}
	}

	public async Task<TransportRouteStopDistanceDto> SaveDistanceAsync(Guid routeId, Guid academicYearId,
		Guid academicMediumId, Guid stopId, TransportRouteStopDistanceInputDto input)
	{
		await access.EnsureScopeAsync(academicYearId, academicMediumId, nameof(SaveDistanceAsync), writing: true);
		await dependencyLock.AcquireAsync();
		await EnsureModelAsync(academicYearId, "DistanceBased");
		await access.EnsureAssignedStopAsync(academicMediumId, routeId, stopId);

		if (!Enum.TryParse<TransportFareDistanceSource>(input.Source, out var source) || source.ToString() != input.Source)
			throw new BusinessException(TransportFareRuleErrorCodes.Invalid).WithData("Field", "source");

		var existing = await reader.GetDistanceAsync(academicYearId, routeId, stopId);
		if (existing == null)
		{
			await distances.InsertAsync(new TransportFareStopDistance(guidGenerator.Create(), tenant.Id!.Value, academicYearId,
				academicMediumId, routeId, stopId, TransportFareService.Pickup, input.DistanceKm, source));
		}
		else
		{
			existing.UpdateDistance(input.DistanceKm, source);
			await distances.UpdateAsync(existing);
		}

		return new TransportRouteStopDistanceDto(input.DistanceKm, source.ToString());
	}

	private async Task EnsureModelAsync(Guid academicYearId, string model)
	{
		if (await pricingModel.GetLockedModelAsync(academicYearId) != model)
			throw new BusinessException(TransportFareRuleErrorCodes.Invalid).WithData("Field", "pricingModel");
	}
}
