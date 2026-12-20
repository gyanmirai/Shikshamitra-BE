using System;
using System.Threading.Tasks;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.Application.Contracts.HR.Calendar.CalendarView;

public interface ICalendarViewAppService : IApplicationService
{
    Task<PagedResultDto<CalendarViewItemDto>> GetViewAsync(GetCalendarViewRequestDto input);

    Task<CalendarItemDetailsDto> GetItemDetailsAsync(Guid itemId);
}
