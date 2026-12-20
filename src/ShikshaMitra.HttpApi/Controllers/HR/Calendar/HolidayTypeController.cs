using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR.Calendar;
using Volo.Abp.Application.Dtos;

namespace ShikshaMitra.Controllers.HR.Calendar;

[ApiController]
[Route("api/calendar/holiday-types")]
[Authorize]
public class HolidayTypeController : ControllerBase
{
    private readonly IHolidayTypeAppService _appService;

    public HolidayTypeController(IHolidayTypeAppService appService)
    {
        _appService = appService;
    }

    [HttpGet]
    [Authorize(ShikshaMitraSubmodulePermissions.HR.Calendar.View)]
    public async Task<ActionResult<PagedResultDto<HolidayTypeDto>>> GetListAsync([FromQuery] GetHolidayTypeListRequestDto input)
    {
        var result = await _appService.GetListAsync(input);
        return Ok(result);
    }

    [HttpGet("{id}")]
    [Authorize(ShikshaMitraSubmodulePermissions.HR.Calendar.View)]
    public async Task<ActionResult<HolidayTypeDto>> GetAsync(Guid id)
    {
        var result = await _appService.GetAsync(id);
        return Ok(result);
    }

    [HttpPost]
    [Authorize(ShikshaMitraSubmodulePermissions.HR.Calendar.Add)]
    public async Task<ActionResult<HolidayTypeDto>> CreateAsync([FromBody] CreateUpdateHolidayTypeDto input)
    {
        var result = await _appService.CreateAsync(input);
        return CreatedAtAction(nameof(GetAsync), new { id = result.Id }, result);
    }

    [HttpPut("{id}")]
    [Authorize(ShikshaMitraSubmodulePermissions.HR.Calendar.Add)]
    public async Task<ActionResult<HolidayTypeDto>> UpdateAsync(Guid id, [FromBody] CreateUpdateHolidayTypeDto input)
    {
        var result = await _appService.UpdateAsync(id, input);
        return Ok(result);
    }

    [HttpDelete("{id}")]
    [Authorize(ShikshaMitraSubmodulePermissions.HR.Calendar.Delete)]
    public async Task<IActionResult> DeleteAsync(Guid id)
    {
        await _appService.DeleteAsync(id);
        return NoContent();
    }
}
