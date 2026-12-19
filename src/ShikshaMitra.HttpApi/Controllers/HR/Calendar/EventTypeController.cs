using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR.Calendar.EventTypes;
using Volo.Abp.Application.Dtos;
using Volo.Abp.AspNetCore.Mvc;

namespace ShikshaMitra.Controllers.HR.Calendar;

[Area("app")]
[Route("api/calendar/event-types")]
[Authorize]
public class EventTypeController : ShikshaMitraController
{
    private readonly IEventTypeAppService _eventTypeAppService;

    public EventTypeController(IEventTypeAppService eventTypeAppService)
    {
        _eventTypeAppService = eventTypeAppService;
    }

    [HttpGet]
    [Authorize(ShikshaMitraSubmodulePermissions.HR.Calendar.View)]
    [ProducesResponseType(typeof(PagedResultDto<EventTypeDto>), StatusCodes.Status200OK)]
    public virtual async Task<PagedResultDto<EventTypeDto>> GetListAsync(
        [FromQuery] GetEventTypeListRequestDto input)
    {
        return await _eventTypeAppService.GetListAsync(input);
    }

    [HttpGet("{id}")]
    [Authorize(ShikshaMitraSubmodulePermissions.HR.Calendar.View)]
    [ProducesResponseType(typeof(EventTypeDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public virtual async Task<EventTypeDto> GetAsync(Guid id)
    {
        return await _eventTypeAppService.GetAsync(id);
    }

    [HttpPost]
    [Authorize(ShikshaMitraSubmodulePermissions.HR.Calendar.Add)]
    [ProducesResponseType(typeof(EventTypeDto), StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public virtual async Task<EventTypeDto> CreateAsync(
        [FromBody] CreateUpdateEventTypeDto input)
    {
        return await _eventTypeAppService.CreateAsync(input);
    }

    [HttpPut("{id}")]
    [Authorize(ShikshaMitraSubmodulePermissions.HR.Calendar.Add)]
    [ProducesResponseType(typeof(EventTypeDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public virtual async Task<EventTypeDto> UpdateAsync(Guid id,
        [FromBody] CreateUpdateEventTypeDto input)
    {
        return await _eventTypeAppService.UpdateAsync(id, input);
    }

    [HttpDelete("{id}")]
    [Authorize(ShikshaMitraSubmodulePermissions.HR.Calendar.Delete)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public virtual async Task DeleteAsync(Guid id)
    {
        await _eventTypeAppService.DeleteAsync(id);
    }
}
