using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.Academic.Mobile;
using Volo.Abp.Content;

namespace ShikshaMitra.Controllers.Academic.Curriculum;

[ApiController, Authorize, ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Route("api/academic/curriculum/teacher-diaries/{id:guid}")]
public class TeacherDiaryLectureNotesController(IDiaryLectureNoteAppService notes) : ShikshaMitraController
{
    [HttpGet("evidence")]
    public Task<DiaryLectureNoteState> Evidence(Guid id) => notes.GetAsync(id);

    [HttpGet("evidence/{materialId:guid}/content")]
    public async Task<IActionResult> Content(Guid id, Guid materialId)
    {
        var file = await notes.GetFileAsync(id, materialId);
        return File(file.Content, file.ContentType);
    }

    [HttpDelete("evidence/{materialId:guid}")]
    public async Task<IActionResult> Delete(Guid id, Guid materialId)
    {
        await notes.DeleteFileAsync(id, materialId);
        return NoContent();
    }

    [HttpPost("evidence")]
    [RequestSizeLimit(11 * 1024 * 1024)]
    public async Task<LectureNoteMaterialDto> Upload(Guid id, IFormFile file, [FromForm] string type, [FromForm] string? caption)
    {
        using var stream = new RemoteStreamContent(file.OpenReadStream(), file.FileName, file.ContentType);
        return await notes.UploadAsync(id, stream, type, caption);
    }

    [HttpPut("lecture-note/share")]
    public async Task<IActionResult> Share(Guid id, [FromBody] ShareLectureNoteInput input)
    {
        await notes.ShareAsync(id, input);
        return NoContent();
    }

    [HttpDelete("lecture-note/share")]
    public async Task<IActionResult> Withdraw(Guid id)
    {
        await notes.WithdrawAsync(id);
        return NoContent();
    }
}
