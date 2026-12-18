using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Students;
using ShikshaMitra.TenantSettings.AcademicYears;
using Volo.Abp;
using Volo.Abp.Authorization;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Guids;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Transport;

public class TransportSharedStopPricing(
	TransportPricingModelReader models,
	TransportRoutePricingScope access,
	TransportRouteStopPricingReader reader,
	IRepository<TransportRouteStopPrice, Guid> prices,
	ITransportSettingsDependencyLock dependencyLock,
	IAuthorizationService authorization,
	StudentScopeAccessService studentScope,
	ICurrentTenant tenant,
	IGuidGenerator ids) : ITransientDependency
{
	internal const string ViewPermission = ShikshaMitraSubmodulePermissions.Transport.Settings_FeeConfiguration.View;
	private const string EditPermission = ShikshaMitraSubmodulePermissions.Transport.Settings_FeeConfiguration.Add;

	public async Task<TransportStopPricingContextDto> GetContextAsync(Guid academicYearId, Guid? stopId)
	{
		var today = await models.GetSchoolDateAsync(DateTime.UtcNow);
		var model = await models.GetConfiguredVersionAsync(academicYearId, today);
		if (model?.Model != nameof(TransportPricingModelType.StopBased))
			return new(academicYearId, false, null, false, null, null, null);

		var canView = await authorization.IsGrantedAsync(ViewPermission);
		var canEdit = canView && await authorization.IsGrantedAsync(EditPermission)
			&& await studentScope.CurrentUserHasAcademicYearWideScopeAsync(academicYearId);
		var latest = canView && stopId.HasValue ? await GetLatestAsync(academicYearId, stopId.Value) : null;
		DateOnly? effectiveFrom = null;
		if (canEdit)
		{
			var year = await access.EnsureScopeAsync(academicYearId, nameof(GetContextAsync));
			effectiveFrom = await GetEffectiveDateAsync(year, today, model.EffectiveFrom, stopId, latest);
		}
		return new(academicYearId, true, model.FeePeriod, canEdit, effectiveFrom, latest?.Amount, latest?.EffectiveFrom);
	}

	public async Task<Dictionary<Guid, TransportRouteStopPrice>> GetVisibleFaresAsync(Guid academicYearId, Guid[] stopIds)
	{
		if (stopIds.Length == 0 || !await authorization.IsGrantedAsync(ViewPermission))
			return [];
		return await reader.GetLatestSharedPricesAsync(academicYearId, stopIds);
	}

	public async Task<TransportRouteStopPrice?> SaveAsync(Guid academicYearId, Guid stopId,
		CreateUpdateTransportStopDto input, bool isNew)
	{
		if (!isNew && input.StopFare == null && input.StopFareEffectiveFrom == null)
			return null;

		await dependencyLock.AcquireAsync();
		var today = await models.GetSchoolDateAsync(DateTime.UtcNow);
		var model = await models.GetConfiguredVersionAsync(academicYearId, today);
		if (model?.Model != nameof(TransportPricingModelType.StopBased))
		{
			if (input.StopFare.HasValue || input.StopFareEffectiveFrom.HasValue)
				throw new BusinessException(TransportFareRuleErrorCodes.Invalid).WithData("Field", "pricingModel");
			return null;
		}

		await authorization.CheckAsync(ViewPermission);
		await authorization.CheckAsync(EditPermission);
		var year = await access.EnsureScopeAsync(academicYearId, nameof(SaveAsync), writing: true);
		if (input.StopFare is not decimal amount)
			throw new BusinessException(TransportFareRuleErrorCodes.StopFareRequired).WithData("Field", "stopFare");
		var latest = isNew ? null : await GetLatestAsync(year.Id, stopId);
		if (latest?.Amount == amount)
			return latest;

		var effective = await GetEffectiveDateAsync(year, today, model.EffectiveFrom, isNew ? null : stopId, latest);
		if (!effective.HasValue || (input.StopFareEffectiveFrom.HasValue && input.StopFareEffectiveFrom != effective))
			throw new BusinessException(TransportFareRuleErrorCodes.VersionRequired).WithData("Field", "stopFareEffectiveFrom");
		var price = TransportRouteStopPrice.CreateShared(ids.Create(), tenant.GetId(), year.Id, stopId, effective.Value, amount);
		return await prices.InsertAsync(price);
	}

	private async Task<TransportRouteStopPrice?> GetLatestAsync(Guid yearId, Guid stopId) =>
		(await reader.GetLatestSharedPricesAsync(yearId, [stopId])).GetValueOrDefault(stopId);

	private async Task<DateOnly?> GetEffectiveDateAsync(AcademicYear year, DateOnly today, DateOnly start,
		Guid? stopId, TransportRouteStopPrice? latest)
	{
		var end = DateOnly.FromDateTime(year.EndDate);
		var candidate = today > start ? today : start;
		if (latest != null)
		{
			var previous = today > latest.EffectiveFrom ? today : latest.EffectiveFrom;
			return previous < end ? previous.AddDays(1) : null;
		}
		if (stopId.HasValue && candidate == today &&
			await prices.AnyAsync(price => price.AcademicYearId == year.Id && price.StopId == stopId.Value &&
				price.RouteId != TransportRouteStopPrice.SharedRouteScope && price.EffectiveFrom <= today))
			return today < end ? today.AddDays(1) : null;
		return candidate <= end ? candidate : null;
	}
}
