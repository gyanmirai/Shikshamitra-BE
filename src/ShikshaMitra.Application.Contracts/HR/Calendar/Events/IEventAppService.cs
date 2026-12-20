using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.Application.Contracts.HR.Calendar.Events;

public interface IEventAppService : ICrudAppService<
    EventDto,
    Guid,
    GetEventListRequestDto,
    CreateUpdateEventDto>
{
    Task<List<EventDto>> GetAllEventsAsync();

    Task<List<EventDto>> GetByTypeAsync(Guid typeId);

    Task<PagedResultDto<EventDto>> GetByStatusAsync(GetEventListRequestDto input);
}
