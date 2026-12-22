using System;
using System.Threading.Tasks;
using ShikshaMitra.Application.Contracts.HR.Calendar.Holidays;
using ShikshaMitra.Communication.Settings;
using ShikshaMitra.HR;
using ShikshaMitra.HR.Calendar.Holidays;
using ShikshaMitra.HR.Calendar.HolidayTypes;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Uow;

namespace ShikshaMitra.Application.HR.Calendar.Holidays;

[RemoteService(false)]
public class HolidayMutationWorkflow(
	IHolidayRepository holidayRepository,
	IHolidayTypeRepository holidayTypeRepository,
	HolidayReadService holidayReadService,
	ICommunicationSettingsLock settingsLock)
	: ApplicationService, ITransientDependency
{
	[UnitOfWork(true)]
	public virtual async Task<HolidayDto> CreateAsync(CreateUpdateHolidayDto input)
	{
		await AcquireTypeLockAsync();
		await SelectHolidayTypeAsync(input.HolidayTypeId);

		var holiday = Holiday.Create(
			CurrentTenant.Id,
			input.AcademicYearId,
			input.HolidayName,
			input.HolidayTypeId,
			input.StartDate,
			input.EndDate,
			input.Description,
			input.AudienceIds,
			input.Attachments
		);

		await holidayRepository.InsertAsync(holiday);
		var holidayDto = ObjectMapper.Map<Holiday, HolidayDto>(holiday);
		holidayDto.Status = (int)holiday.GetStatus(CurrentBusinessDate());
		await holidayReadService.PopulateHolidayTypeAsync(holidayDto);
		return holidayDto;
	}

	[UnitOfWork(true)]
	public virtual async Task<HolidayDto> UpdateAsync(Guid id, CreateUpdateHolidayDto input)
	{
		await AcquireTypeLockAsync();
		var holiday = await holidayReadService.GetVisibleEntityAsync(id);
		await SelectHolidayTypeAsync(input.HolidayTypeId, holiday.HolidayTypeId);

		holiday.Update(
			input.HolidayName,
			input.HolidayTypeId,
			input.StartDate,
			input.EndDate,
			input.Description,
			input.AudienceIds,
			input.Attachments
		);

		await holidayRepository.UpdateAsync(holiday);
		var holidayDto = ObjectMapper.Map<Holiday, HolidayDto>(holiday);
		holidayDto.Status = (int)holiday.GetStatus(CurrentBusinessDate());
		await holidayReadService.PopulateHolidayTypeAsync(holidayDto);
		return holidayDto;
	}

	private Task AcquireTypeLockAsync() =>
		settingsLock.AcquireAsync(CurrentTenant.Id ?? Guid.Empty, "holiday-types");

	private async Task SelectHolidayTypeAsync(Guid holidayTypeId, Guid? existingTypeId = null)
	{
		var holidayType = await holidayTypeRepository.FindAsync(holidayTypeId)
			?? throw new BusinessException(HRErrorCodes.HolidayTypeNotFound);
		if (!holidayType.IsActive && holidayTypeId != existingTypeId)
			throw new BusinessException(CommunicationSettingRules.Archived);
		if (!holidayType.HasBeenUsed)
		{
			holidayType.HasBeenUsed = true;
			await holidayTypeRepository.UpdateAsync(holidayType);
		}
	}

	private DateOnly CurrentBusinessDate() =>
		DateOnly.FromDateTime(Clock.Now);
}
