using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.Common.Responses;
using ShikshaMitra.Students.Portal;
using Volo.Abp.AspNetCore.Mvc;

namespace ShikshaMitra.HttpApi.Controllers.Students.Portal;

[ApiController, Authorize]
[Route("api/mobile/v1/students/{studentId:guid}/my-day")]
public class MobileStudentMyDayController(IMobileStudentMyDayAppService service) : AbpController
{
    [HttpGet]
    public async Task<Result<MobileStudentMyDayDto>> GetAsync(Guid studentId, [FromQuery] DateOnly preparationDate) =>
        Result.Success(await service.GetAsync(studentId, preparationDate));

    [HttpPost("notes")]
    public async Task<Result<MobileStudentMyDayNoteDto>> CreateNoteAsync(Guid studentId, [FromBody] CreateMobileStudentMyDayNoteInput input) =>
        Result.Success(await service.CreateNoteAsync(studentId, input));

    [HttpPut("notes/{noteId:guid}")]
    public async Task<Result<MobileStudentMyDayNoteDto>> UpdateNoteAsync(Guid studentId, Guid noteId, [FromBody] UpdateMobileStudentMyDayNoteInput input) =>
        Result.Success(await service.UpdateNoteAsync(studentId, noteId, input));

    [HttpDelete("notes/{noteId:guid}")]
    public async Task<Result<bool>> DeleteNoteAsync(Guid studentId, Guid noteId)
    {
        await service.DeleteNoteAsync(studentId, noteId);
        return Result.Success(true);
    }

    [HttpPut("acknowledgements")]
    public async Task<Result<MobileStudentMyDayAcknowledgementDto>> SetAcknowledgementAsync(Guid studentId, [FromBody] SetMobileStudentMyDayAcknowledgementInput input) =>
        Result.Success(await service.SetAcknowledgementAsync(studentId, input));
}
