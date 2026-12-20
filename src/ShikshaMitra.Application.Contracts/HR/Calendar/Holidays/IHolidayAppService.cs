using System;
using System.Threading.Tasks;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.Application.Contracts.HR.Calendar.Holidays;

public interface IHolidayAppService : ICrudAppService<
    HolidayDto,
    Guid,
    GetHolidayListRequestDto,
    CreateUpdateHolidayDto>
{
    Task<Volo.Abp.Application.Dtos.PagedResultDto<HolidayDto>> GetListByNameAsync(GetHolidayListRequestDto input);

    Task<System.Collections.Generic.List<HolidayDto>> GetAllHolidaysAsync();

    Task<System.Collections.Generic.List<HolidayDto>> GetByTypeAsync(Guid typeId);

    Task<Volo.Abp.Application.Dtos.PagedResultDto<HolidayDto>> GetByStatusAsync(GetHolidayListRequestDto input);
}
