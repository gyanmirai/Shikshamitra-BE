using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.Academic.Mobile;
using ShikshaMitra.Common.Responses;

namespace ShikshaMitra.Controllers.Academic.Mobile;

[ApiController, Authorize, ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Route("api/mobile/v1/academics/lecture-notes")]
public class MobileLectureNotesController(IMobileLectureNoteAppService notes) : ShikshaMitraController
{
    [HttpGet]
    public async Task<Result<MobilePage<MobileLectureNoteRow>>> List([FromQuery] Guid subjectId, [FromQuery] MobileListInput input) =>
        Result.Success(await notes.GetListAsync(subjectId, input));

    [HttpGet("by-date")]
    public async Task<Result<MobilePage<MobileLectureNoteByDateRow>>> ByDate([FromQuery] MobileListInput input) =>
        Result.Success(await notes.GetListByDateAsync(input));

    [HttpGet("{id:guid}")]
    public async Task<Result<MobileLectureNoteDetail>> Get(Guid id, [FromQuery] MobileAcademicInput input) =>
        Result.Success(await notes.GetAsync(id, input));

    [HttpGet("{id:guid}/materials/{materialId:guid}/content")]
    public async Task<IActionResult> Content(Guid id, Guid materialId, [FromQuery] MobileAcademicInput input)
    {
        var file = await notes.GetFileAsync(id, materialId, input);
        return File(file.Content, file.ContentType, file.Name);
    }

    [HttpGet("{id:guid}/materials/{materialId:guid}/thumbnail")]
    public async Task<IActionResult> Thumbnail(Guid id, Guid materialId, [FromQuery] MobileAcademicInput input)
    {
        var file = await notes.GetFileAsync(id, materialId, input, thumbnail: true);
        return File(file.Content, file.ContentType);
    }
}
