using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.Transport;

public record TransportPricingVersionDto(Guid Id, string Model, string FeePeriod, DateOnly EffectiveFrom,
	decimal? Amount, decimal? RatePerKm);

public record TransportPricingModelStateDto(bool CanManage, bool IsLocked, DateOnly AcademicYearStart,
	DateOnly AcademicYearEnd, DateOnly Today, TransportPricingVersionDto? Current,
	IReadOnlyList<TransportPricingVersionDto> Scheduled, bool CanUnlock = false,
	bool UnlockRequiresWarning = false, Guid? EditId = null);

public record LockTransportPricingModelDto(string Model, string FeePeriod, DateOnly EffectiveFrom,
	decimal? Amount = null, decimal? RatePerKm = null, Guid? EditId = null);

public record UnlockTransportPricingModelDto(Guid ExpectedVersionId, bool AcknowledgeUsage = false);

public record ScheduleTransportPricingRateDto(DateOnly EffectiveFrom, decimal? Amount = null,
	decimal? RatePerKm = null);

public interface ITransportPricingModelAppService : IApplicationService
{
	Task<TransportPricingModelStateDto> GetAsync(Guid academicYearId);
	Task<TransportPricingModelStateDto> LockAsync(Guid academicYearId, LockTransportPricingModelDto input);
	Task<TransportPricingModelStateDto> UnlockAsync(Guid academicYearId, UnlockTransportPricingModelDto input);
	Task<TransportPricingModelStateDto> ScheduleRateAsync(Guid academicYearId, ScheduleTransportPricingRateDto input);
}
