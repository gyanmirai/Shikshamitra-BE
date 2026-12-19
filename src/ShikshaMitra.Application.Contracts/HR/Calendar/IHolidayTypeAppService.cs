using System;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.HR.Calendar;

public interface IHolidayTypeAppService : ICrudAppService<HolidayTypeDto, Guid, GetHolidayTypeListRequestDto, CreateUpdateHolidayTypeDto>
{
}
