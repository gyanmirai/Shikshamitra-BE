using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Volo.Abp;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Transport;

public record TransportPricingRate(Guid Id, DateOnly EffectiveFrom, decimal? Amount, decimal? RatePerKm,
	Guid? SavedBy, DateTime SavedAtUtc);

public class TransportPricingModel : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
	private const decimal MaximumRate = 99_999_999.99m;

	public Guid? TenantId { get; private set; }
	public Guid AcademicYearId { get; private set; }
	public TransportPricingModelType Model { get; private set; }
	public TransportFeeFrequency FeePeriod { get; private set; }
	public string RateHistory { get; private set; } = null!;

	private TransportPricingModel() { }

	public TransportPricingModel(Guid id, Guid tenantId, Guid academicYearId, TransportPricingModelType model,
		TransportFeeFrequency feePeriod, DateOnly effectiveFrom, decimal? amount, decimal? ratePerKm,
		Guid? savedBy, DateTime savedAtUtc) : base(id)
	{
		if (!Enum.IsDefined(model))
			throw new BusinessException(TransportPricingModelErrorCodes.InvalidModel);
		if (!Enum.IsDefined(feePeriod))
			throw new BusinessException(TransportPricingModelErrorCodes.InvalidFeePeriod);

		TenantId = tenantId;
		AcademicYearId = academicYearId;
		Model = model;
		FeePeriod = feePeriod;
		RateHistory = JsonSerializer.Serialize(new[] { CreateRate(effectiveFrom, amount, ratePerKm, savedBy, savedAtUtc) });
	}

	public IReadOnlyList<TransportPricingRate> GetRates() =>
		JsonSerializer.Deserialize<List<TransportPricingRate>>(RateHistory)!;

	public TransportPricingRate? GetRateOn(DateOnly date) => GetRates().LastOrDefault(rate => rate.EffectiveFrom <= date);

	public void ScheduleRate(DateOnly effectiveFrom, DateOnly today, decimal? amount, decimal? ratePerKm,
		Guid? savedBy, DateTime savedAtUtc)
	{
		if (Model == TransportPricingModelType.StopBased)
			throw new BusinessException(TransportPricingModelErrorCodes.StopBasedRateRevision);

		var rates = GetRates();
		if (effectiveFrom <= today || effectiveFrom <= rates[^1].EffectiveFrom)
			throw new BusinessException(TransportPricingModelErrorCodes.RevisionDateRequired);

		var revision = CreateRate(effectiveFrom, amount, ratePerKm, savedBy, savedAtUtc);
		RateHistory = JsonSerializer.Serialize(rates.Append(revision));
	}

	private TransportPricingRate CreateRate(DateOnly effectiveFrom, decimal? amount, decimal? ratePerKm,
		Guid? savedBy, DateTime savedAtUtc)
	{
		if ((Model != TransportPricingModelType.SchoolFixed && amount.HasValue)
			|| (Model != TransportPricingModelType.DistanceBased && ratePerKm.HasValue))
			throw new BusinessException(TransportPricingModelErrorCodes.UnexpectedRateFields);
		if (Model == TransportPricingModelType.SchoolFixed && !IsValidRate(amount, minimum: 0m))
			throw new BusinessException(TransportPricingModelErrorCodes.InvalidAmount);
		if (Model == TransportPricingModelType.DistanceBased && !IsValidRate(ratePerKm, minimum: 0.01m))
			throw new BusinessException(TransportPricingModelErrorCodes.InvalidRate);

		return new TransportPricingRate(Guid.NewGuid(), effectiveFrom, amount, ratePerKm, savedBy, savedAtUtc);
	}

	private static bool IsValidRate(decimal? rate, decimal minimum) =>
		rate is decimal value && value >= minimum && value <= MaximumRate && decimal.Round(value, 2) == value;
}
