using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.Application.Contracts.HR.Calendar.Holidays;
using ShikshaMitra.Communication;
using ShikshaMitra.Constants.Permissions;
using Volo.Abp.Application.Dtos;
using Volo.Abp.AspNetCore.Mvc;

namespace ShikshaMitra.Controllers.HR.Calendar;

[Area("app")]
[Route("api/calendar/holidays")]
[Authorize]
public class HolidayController : ShikshaMitraController
{
    private readonly IHolidayAppService _holidayAppService;
    private readonly ICalendarCommunicationAppService _calendarCommunicationAppService;

    public HolidayController(
        IHolidayAppService holidayAppService,
        ICalendarCommunicationAppService calendarCommunicationAppService)
    {
        _holidayAppService = holidayAppService;
        _calendarCommunicationAppService = calendarCommunicationAppService;
    }

    [HttpGet]
    [Authorize(ShikshaMitraSubmodulePermissions.HR.Calendar.View)]
    [ProducesResponseType(typeof(PagedResultDto<HolidayDto>), StatusCodes.Status200OK)]
    public virtual async Task<PagedResultDto<HolidayDto>> GetListAsync(
        [FromQuery] GetHolidayListRequestDto input)
    {
        return await _holidayAppService.GetListAsync(input);
    }

    [HttpGet("{id}")]
    [Authorize(ShikshaMitraSubmodulePermissions.HR.Calendar.View)]
    [ProducesResponseType(typeof(HolidayDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public virtual async Task<HolidayDto> GetAsync(Guid id)
    {
        return await _holidayAppService.GetAsync(id);
    }

    [HttpPost("{id}/communication/announcement")]
    [Authorize(ShikshaMitraSubmodulePermissions.HR.Calendar.View)]
    [ProducesResponseType(typeof(CalendarCommunicationResultDto), StatusCodes.Status200OK)]
    public virtual async Task<CalendarCommunicationResultDto> AnnounceAsync(
        Guid id,
        [FromBody] CalendarCommunicationRequestDto input)
    {
        return await _calendarCommunicationAppService.AnnounceHolidayAsync(id, input);
    }

    [HttpPost]
    [Authorize(ShikshaMitraSubmodulePermissions.HR.Calendar.Add)]
    [ProducesResponseType(typeof(HolidayDto), StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public virtual async Task<HolidayDto> CreateAsync(
        [FromQuery] Guid academicYearId,
        [FromBody] CreateUpdateHolidayDto input)
    {
        input.AcademicYearId = academicYearId;
        return await _holidayAppService.CreateAsync(input);
    }

    [HttpPut("{id}")]
    [Authorize(ShikshaMitraSubmodulePermissions.HR.Calendar.Add)]
    [ProducesResponseType(typeof(HolidayDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public virtual async Task<HolidayDto> UpdateAsync(Guid id,
        [FromBody] CreateUpdateHolidayDto input)
    {
        return await _holidayAppService.UpdateAsync(id, input);
    }

    [HttpDelete("{id}")]
    [Authorize(ShikshaMitraSubmodulePermissions.HR.Calendar.Delete)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public virtual async Task DeleteAsync(Guid id)
    {
        await _holidayAppService.DeleteAsync(id);
    }

    [HttpGet("by-type/{typeId}")]
    [Authorize(ShikshaMitraSubmodulePermissions.HR.Calendar.View)]
    [ProducesResponseType(typeof(PagedResultDto<HolidayDto>), StatusCodes.Status200OK)]
    public virtual async Task<PagedResultDto<HolidayDto>> GetByTypeAsync(
        Guid typeId,
        [FromQuery] GetHolidayListRequestDto input)
    {
        input.TypeId = typeId;
        return await _holidayAppService.GetListAsync(input);
    }

    [HttpGet("by-status/{status}")]
    [Authorize(ShikshaMitraSubmodulePermissions.HR.Calendar.View)]
    [ProducesResponseType(typeof(PagedResultDto<HolidayDto>), StatusCodes.Status200OK)]
    public virtual async Task<PagedResultDto<HolidayDto>> GetByStatusAsync(
        int status,
        [FromQuery] GetHolidayListRequestDto input)
    {
        input.Status = status;
        return await _holidayAppService.GetByStatusAsync(input);
    }
}
