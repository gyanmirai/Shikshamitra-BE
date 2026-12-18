using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Volo.Abp;
using Volo.Abp.Data;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Transport;

public record TransportPricingRate(Guid Id, DateOnly EffectiveFrom, decimal? Amount, decimal? RatePerKm,
	Guid? SavedBy, DateTime SavedAtUtc, TransportPricingModelType? Model = null,
	TransportFeeFrequency? FeePeriod = null);

public class TransportPricingModel : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
	private const decimal MaximumRate = 99_999_999.99m;
	private const string EditIdKey = "PricingEditId";

	public Guid? TenantId { get; private set; }
	public Guid AcademicYearId { get; private set; }
	public TransportPricingModelType Model { get; private set; }
	public TransportFeeFrequency FeePeriod { get; private set; }
	public string RateHistory { get; private set; } = null!;
	public Guid? EditId => this.GetProperty<Guid?>(EditIdKey);
	public bool IsLocked => !EditId.HasValue;

	private TransportPricingModel() { }

	public TransportPricingModel(Guid id, Guid tenantId, Guid academicYearId, TransportPricingModelType model,
		TransportFeeFrequency feePeriod, DateOnly effectiveFrom, decimal? amount, decimal? ratePerKm,
		Guid? savedBy, DateTime savedAtUtc) : base(id)
	{
		TenantId = tenantId;
		AcademicYearId = academicYearId;
		Model = model;
		FeePeriod = feePeriod;
		RateHistory = JsonSerializer.Serialize(new[] { CreateRate(effectiveFrom, amount, ratePerKm, savedBy, savedAtUtc, model, feePeriod) });
	}

	public IReadOnlyList<TransportPricingRate> GetRates() =>
		JsonSerializer.Deserialize<List<TransportPricingRate>>(RateHistory)!;

	public TransportPricingRate? GetRateOn(DateOnly date) => GetRates().LastOrDefault(rate => rate.EffectiveFrom <= date);

	public void Unlock(Guid editId, Guid actorId, DateTime atUtc)
	{
		if (!IsLocked)
			throw new BusinessException(TransportPricingModelErrorCodes.PricingChanged);
		this.SetProperty(EditIdKey, editId);
		this.SetProperty("LastPricingUnlockBy", actorId);
		this.SetProperty("LastPricingUnlockAtUtc", atUtc);
	}

	public void Relock(Guid? editId, TransportPricingModelType model, TransportFeeFrequency period,
		DateOnly effectiveFrom, DateOnly today, decimal? amount, decimal? ratePerKm, Guid? savedBy, DateTime savedAtUtc)
	{
		if (IsLocked || editId != EditId)
			throw new BusinessException(TransportPricingModelErrorCodes.PricingChanged);

		var rates = GetRates();
		EnsureLaterDate(effectiveFrom, today, rates[^1].EffectiveFrom);
		var rate = CreateRate(effectiveFrom, amount, ratePerKm, savedBy, savedAtUtc, model, period);
		RateHistory = JsonSerializer.Serialize(rates.Append(rate));
		ExtraProperties.Remove(EditIdKey);
	}

	public void ScheduleRate(DateOnly effectiveFrom, DateOnly today, decimal? amount, decimal? ratePerKm,
		Guid? savedBy, DateTime savedAtUtc)
	{
		if (!IsLocked)
			throw new BusinessException(TransportPricingModelErrorCodes.PricingChanged);
		var rates = GetRates();
		var latest = rates[^1];
		var model = latest.Model ?? Model;
		if (model == TransportPricingModelType.StopBased)
			throw new BusinessException(TransportPricingModelErrorCodes.StopBasedRateRevision);

		EnsureLaterDate(effectiveFrom, today, latest.EffectiveFrom);
		var revision = CreateRate(effectiveFrom, amount, ratePerKm, savedBy, savedAtUtc, model, latest.FeePeriod ?? FeePeriod);
		RateHistory = JsonSerializer.Serialize(rates.Append(revision));
	}

	private static void EnsureLaterDate(DateOnly date, DateOnly today, DateOnly latest)
	{
		if (date <= today || date <= latest)
			throw new BusinessException(TransportPricingModelErrorCodes.RevisionDateRequired);
	}

	private static TransportPricingRate CreateRate(DateOnly effectiveFrom, decimal? amount, decimal? ratePerKm,
		Guid? savedBy, DateTime savedAtUtc, TransportPricingModelType model, TransportFeeFrequency period)
	{
		if (!Enum.IsDefined(model))
			throw new BusinessException(TransportPricingModelErrorCodes.InvalidModel);
		if (!Enum.IsDefined(period))
			throw new BusinessException(TransportPricingModelErrorCodes.InvalidFeePeriod);
		if ((model != TransportPricingModelType.SchoolFixed && amount.HasValue)
			|| (model != TransportPricingModelType.DistanceBased && ratePerKm.HasValue))
			throw new BusinessException(TransportPricingModelErrorCodes.UnexpectedRateFields);
		if (model == TransportPricingModelType.SchoolFixed && !IsValidRate(amount, minimum: 0m))
			throw new BusinessException(TransportPricingModelErrorCodes.InvalidAmount);
		if (model == TransportPricingModelType.DistanceBased && !IsValidRate(ratePerKm, minimum: 0.01m))
			throw new BusinessException(TransportPricingModelErrorCodes.InvalidRate);

		return new TransportPricingRate(Guid.NewGuid(), effectiveFrom, amount, ratePerKm, savedBy, savedAtUtc, model, period);
	}

	private static bool IsValidRate(decimal? rate, decimal minimum) =>
		rate is decimal value && value >= minimum && value <= MaximumRate && decimal.Round(value, 2) == value;
}
