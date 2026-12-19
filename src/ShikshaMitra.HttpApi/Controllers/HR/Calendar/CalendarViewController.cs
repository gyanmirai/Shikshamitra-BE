using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.Application.Contracts.HR.Calendar.CalendarView;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Controllers;
using Volo.Abp.Application.Dtos;

namespace ShikshaMitra.HttpApi.Controllers.HR.Calendar;

[ApiController]
[Route("api/calendar")]
[Produces("application/json")]
[Authorize(ShikshaMitraSubmodulePermissions.HR.Calendar.View)]
public class CalendarViewController : ShikshaMitraController
{
    private readonly ICalendarViewAppService _calendarViewAppService;

    public CalendarViewController(ICalendarViewAppService calendarViewAppService)
    {
        _calendarViewAppService = calendarViewAppService;
    }

    [HttpGet("view")]
    [ProducesResponseType(typeof(PagedResultDto<CalendarViewItemDto>), 200)]
    public async Task<ActionResult<PagedResultDto<CalendarViewItemDto>>> GetViewAsync(
        [FromQuery] GetCalendarViewRequestDto input)
    {
        var result = await _calendarViewAppService.GetViewAsync(input);
        return Ok(result);
    }

    [HttpGet("items/{itemId}")]
    [ProducesResponseType(typeof(CalendarItemDetailsDto), 200)]
    [ProducesResponseType(404)]
    public async Task<ActionResult<CalendarItemDetailsDto>> GetItemDetailsAsync(Guid itemId)
    {
        var result = await _calendarViewAppService.GetItemDetailsAsync(itemId);
        return Ok(result);
    }
}
