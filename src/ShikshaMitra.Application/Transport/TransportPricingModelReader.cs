using System;
using System.Linq;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.TenantSettings.AcademicYears;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Transport;

public class TransportPricingModelReader(
	IRepository<TransportPricingModel, Guid> pricingModels,
	IReadOnlyRepository<AcademicYear, Guid> academicYears,
	ICurrentTenant currentTenant,
	NotificationSchoolTimeZone timeZone) : ITransientDependency
{
	public async Task<TransportPricingVersionDto?> ResolveAsync(Guid academicYearId, DateOnly effectiveDate)
	{
		var model = await FindAsync(academicYearId);
		if (model == null)
			return null;

		var year = await academicYears.FindAsync(academicYearId);
		if (year == null || year.TenantId != currentTenant.Id || !CoversDate(year, effectiveDate))
			return null;

		var rate = model.GetRateOn(effectiveDate);
		return rate != null ? ToVersion(model, rate) : null;
	}

	public async Task<string?> GetLockedModelAsync(Guid academicYearId) =>
		(await GetConfiguredVersionAsync(academicYearId))?.Model;

	internal async Task<TransportPricingVersionDto?> GetConfiguredVersionAsync(Guid academicYearId, DateOnly? asOf = null)
	{
		var model = await FindAsync(academicYearId);
		if (model == null)
			return null;
		var today = asOf ?? await GetSchoolDateAsync(DateTime.UtcNow);
		var rates = model.GetRates();
		return ToVersion(model, rates.LastOrDefault(rate => rate.EffectiveFrom <= today) ?? rates[0]);
	}

	public async Task<DateOnly> GetSchoolDateAsync(DateTime timestamp)
	{
		var utc = timestamp.Kind == DateTimeKind.Unspecified
			? DateTime.SpecifyKind(timestamp, DateTimeKind.Utc)
			: timestamp.ToUniversalTime();
		return DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(utc, await timeZone.GetAsync()));
	}

	internal Task<TransportPricingModel?> FindAsync(Guid academicYearId)
	{
		var tenantId = currentTenant.Id;
		return tenantId.HasValue
			? pricingModels.FindAsync(model => model.TenantId == tenantId && model.AcademicYearId == academicYearId)
			: Task.FromResult<TransportPricingModel?>(null);
	}

	internal static TransportPricingVersionDto ToVersion(TransportPricingModel model, TransportPricingRate rate) =>
		new(rate.Id, (rate.Model ?? model.Model).ToString(), (rate.FeePeriod ?? model.FeePeriod).ToString(),
			rate.EffectiveFrom, rate.Amount, rate.RatePerKm);

	internal static bool CoversDate(AcademicYear year, DateOnly date) =>
		date >= DateOnly.FromDateTime(year.StartDate) && date <= DateOnly.FromDateTime(year.EndDate);
}
