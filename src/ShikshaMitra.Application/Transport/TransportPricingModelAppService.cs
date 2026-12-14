using System;
using System.Data;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Students;
using ShikshaMitra.TenantSettings.AcademicYears;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;

namespace ShikshaMitra.Transport;

[Authorize(ShikshaMitraSubmodulePermissions.Transport.Settings_FeeConfiguration.View)]
[RemoteService(false)]
public class TransportPricingModelAppService(
	IRepository<TransportPricingModel, Guid> pricingModels,
	IReadOnlyRepository<AcademicYear, Guid> years,
	StudentScopeAccessService studentScope,
	TransportPricingModelReader pricing,
	ITransportSettingsDependencyLock dependencyLock,
	IUnitOfWorkManager units) : ApplicationService, ITransportPricingModelAppService
{
	private const string AddPermission = ShikshaMitraSubmodulePermissions.Transport.Settings_FeeConfiguration.Add;

	public virtual async Task<TransportPricingModelStateDto> GetAsync(Guid academicYearId)
	{
		var year = await GetAcademicYearAsync(academicYearId, nameof(GetAsync));
		var canManage = await AuthorizationService.IsGrantedAsync(AddPermission)
			&& await studentScope.CurrentUserHasAcademicYearWideScopeAsync(academicYearId);
		return BuildState(year, await pricing.FindAsync(year.Id), await pricing.GetSchoolDateAsync(DateTime.UtcNow), canManage);
	}

	[Authorize(AddPermission)]
	public virtual async Task<TransportPricingModelStateDto> LockAsync(Guid academicYearId, LockTransportPricingModelDto input)
	{
		using var unit = BeginWrite();
		var year = await GetAcademicYearForWriteAsync(academicYearId, nameof(LockAsync));
		var modelType = Parse<TransportPricingModelType>(input.Model, TransportPricingModelErrorCodes.InvalidModel);
		var period = Parse<TransportFeeFrequency>(input.FeePeriod, TransportPricingModelErrorCodes.InvalidFeePeriod);
		EnsureEffectiveDate(year, input.EffectiveFrom);
		var now = DateTime.UtcNow;
		var today = await pricing.GetSchoolDateAsync(now);

		await dependencyLock.AcquireAsync();
		if (await pricing.FindAsync(year.Id) != null)
			throw new BusinessException(TransportPricingModelErrorCodes.AlreadyLocked);
		var model = new TransportPricingModel(GuidGenerator.Create(), CurrentTenant.GetId(), year.Id,
			modelType, period, input.EffectiveFrom, input.Amount, input.RatePerKm, CurrentUser.Id, now);
		await pricingModels.InsertAsync(model);
		await unit.CompleteAsync();
		return BuildState(year, model, today, canManage: true);
	}

	[Authorize(AddPermission)]
	public virtual async Task<TransportPricingModelStateDto> ScheduleRateAsync(Guid academicYearId,
		ScheduleTransportPricingRateDto input)
	{
		using var unit = BeginWrite();
		var year = await GetAcademicYearForWriteAsync(academicYearId, nameof(ScheduleRateAsync));
		EnsureEffectiveDate(year, input.EffectiveFrom);

		await dependencyLock.AcquireAsync();
		var model = await pricing.FindAsync(year.Id)
			?? throw new BusinessException(TransportPricingModelErrorCodes.ModelRequired);
		var now = DateTime.UtcNow;
		var today = await pricing.GetSchoolDateAsync(now);
		model.ScheduleRate(input.EffectiveFrom, today, input.Amount, input.RatePerKm, CurrentUser.Id, now);
		await pricingModels.UpdateAsync(model);
		await unit.CompleteAsync();
		return BuildState(year, model, today, canManage: true);
	}

	private IUnitOfWork BeginWrite() => units.Begin(new AbpUnitOfWorkOptions
		{ IsTransactional = true, IsolationLevel = IsolationLevel.ReadCommitted }, requiresNew: true);

	private async Task<AcademicYear> GetAcademicYearAsync(Guid academicYearId, string operation)
	{
		if (!CurrentTenant.Id.HasValue || academicYearId == Guid.Empty)
			throw AccessDenied(academicYearId, operation);
		await studentScope.EnsureCanAccessAcademicYearAsync(academicYearId, operation);
		var year = await years.FindAsync(academicYearId);
		if (year == null || year.TenantId != CurrentTenant.Id)
			throw AccessDenied(academicYearId, operation);
		return year;
	}

	private async Task<AcademicYear> GetAcademicYearForWriteAsync(Guid academicYearId, string operation)
	{
		var year = await GetAcademicYearAsync(academicYearId, operation);
		if (!await studentScope.CurrentUserHasAcademicYearWideScopeAsync(academicYearId))
			throw AccessDenied(academicYearId, operation);
		return year;
	}

	private static TransportPricingModelStateDto BuildState(AcademicYear year, TransportPricingModel? model,
		DateOnly today, bool canManage)
	{
		var start = DateOnly.FromDateTime(year.StartDate);
		var end = DateOnly.FromDateTime(year.EndDate);
		if (model == null)
			return new(canManage, false, start, end, today, null, []);

		var versions = model.GetRates().Select(rate => TransportPricingModelReader.ToVersion(model, rate)).ToArray();
		return new(canManage, true, start, end, today, versions.LastOrDefault(version => version.EffectiveFrom <= today),
			versions.Where(version => version.EffectiveFrom > today).ToArray());
	}

	private static void EnsureEffectiveDate(AcademicYear year, DateOnly date)
	{
		if (!TransportPricingModelReader.CoversDate(year, date))
			throw new BusinessException(TransportPricingModelErrorCodes.EffectiveDateOutsideAcademicYear);
	}

	private static T Parse<T>(string value, string error) where T : struct, Enum =>
		Enum.TryParse<T>(value, out var parsed) && Enum.IsDefined(parsed) && parsed.ToString() == value
			? parsed : throw new BusinessException(error);

	private static BusinessException AccessDenied(Guid academicYearId, string operation) =>
		new BusinessException(UserScopeErrorCodes.AccessDenied)
			.WithData("AcademicYearId", academicYearId)
			.WithData("Operation", operation);
}
