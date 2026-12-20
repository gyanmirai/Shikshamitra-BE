using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.Application.Contracts.HR.Calendar.Events;
using ShikshaMitra.Communication;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Controllers;
using Volo.Abp.Application.Dtos;

namespace ShikshaMitra.HttpApi.Controllers.HR.Calendar;

[ApiController]
[Route("api/calendar/events")]
[Produces("application/json")]
[Authorize]
public class EventController : ShikshaMitraController
{
    private readonly IEventAppService _eventAppService;
    private readonly ICalendarCommunicationAppService _calendarCommunicationAppService;

    public EventController(
        IEventAppService eventAppService,
        ICalendarCommunicationAppService calendarCommunicationAppService)
    {
        _eventAppService = eventAppService;
        _calendarCommunicationAppService = calendarCommunicationAppService;
    }

    [HttpGet]
    [Authorize(ShikshaMitraSubmodulePermissions.HR.Calendar.View)]
    [ProducesResponseType(typeof(PagedResultDto<EventDto>), 200)]
    public async Task<ActionResult<PagedResultDto<EventDto>>> GetListAsync([FromQuery] GetEventListRequestDto input)
    {
        var result = await _eventAppService.GetListAsync(input);
        return Ok(result);
    }

    [HttpGet("{id}")]
    [Authorize(ShikshaMitraSubmodulePermissions.HR.Calendar.View)]
    [ProducesResponseType(typeof(EventDto), 200)]
    [ProducesResponseType(404)]
    public async Task<ActionResult<EventDto>> GetAsync(Guid id)
    {
        var result = await _eventAppService.GetAsync(id);
        return Ok(result);
    }

    [HttpPost("{id}/communication/announcement")]
    [Authorize(ShikshaMitraSubmodulePermissions.HR.Calendar.View)]
    [ProducesResponseType(typeof(CalendarCommunicationResultDto), 200)]
    public async Task<ActionResult<CalendarCommunicationResultDto>> AnnounceAsync(
        Guid id,
        [FromBody] CalendarCommunicationRequestDto input)
    {
        var result = await _calendarCommunicationAppService.AnnounceEventAsync(id, input);
        return Ok(result);
    }

    [HttpPost]
    [Authorize(ShikshaMitraSubmodulePermissions.HR.Calendar.Add)]
    [ProducesResponseType(typeof(EventDto), 201)]
    [ProducesResponseType(400)]
    public async Task<ActionResult<EventDto>> CreateAsync([FromQuery] Guid academicYearId, [FromBody] CreateUpdateEventDto input)
    {
        input.AcademicYearId = academicYearId;
        var result = await _eventAppService.CreateAsync(input);
        return CreatedAtAction(nameof(GetAsync), new { id = result.Id }, result);
    }

    [HttpPut("{id}")]
    [Authorize(ShikshaMitraSubmodulePermissions.HR.Calendar.Add)]
    [ProducesResponseType(typeof(EventDto), 200)]
    [ProducesResponseType(404)]
    [ProducesResponseType(400)]
    public async Task<ActionResult<EventDto>> UpdateAsync(Guid id, [FromBody] CreateUpdateEventDto input)
    {
        var result = await _eventAppService.UpdateAsync(id, input);
        return Ok(result);
    }

    [HttpDelete("{id}")]
    [Authorize(ShikshaMitraSubmodulePermissions.HR.Calendar.Delete)]
    [ProducesResponseType(204)]
    [ProducesResponseType(404)]
    public async Task<ActionResult> DeleteAsync(Guid id)
    {
        await _eventAppService.DeleteAsync(id);
        return NoContent();
    }

    [HttpGet("by-type/{typeId}")]
    [Authorize(ShikshaMitraSubmodulePermissions.HR.Calendar.View)]
    [ProducesResponseType(typeof(PagedResultDto<EventDto>), 200)]
    public async Task<ActionResult<PagedResultDto<EventDto>>> GetByTypeAsync(
        Guid typeId,
        [FromQuery] GetEventListRequestDto input)
    {
        input.TypeId = typeId;
        var result = await _eventAppService.GetListAsync(input);
        return Ok(result);
    }

    [HttpGet("by-status/{status}")]
    [Authorize(ShikshaMitraSubmodulePermissions.HR.Calendar.View)]
    [ProducesResponseType(typeof(PagedResultDto<EventDto>), 200)]
    public async Task<ActionResult<PagedResultDto<EventDto>>> GetByStatusAsync([FromRoute] int status, [FromQuery] GetEventListRequestDto input)
    {
        input.Status = status;
        var result = await _eventAppService.GetByStatusAsync(input);
        return Ok(result);
    }
}
