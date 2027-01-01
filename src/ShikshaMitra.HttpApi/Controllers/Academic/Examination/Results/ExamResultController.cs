using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.Academic.Examination.Results;
using ShikshaMitra.Academic.Examination.Results.Dtos;
using ShikshaMitra.Constants.Permissions;
using Volo.Abp;

namespace ShikshaMitra.Controllers.Academic.Examination.Results;

[RemoteService(Name = "ShikshaMitra")]
[Route("api/academics/results")]
[Authorize]
[ApiController]
public class ExamResultController(
    IExamResultAppService examResultAppService
) : ShikshaMitraController
{
    /// <summary>
    /// Returns a readiness checklist for result generation.
    /// </summary>
    [HttpGet("readiness")]
    [Authorize(ShikshaMitraSubmodulePermissions.Academics.Examination_ResultCreation.View)]
    public Task<ResultReadinessDto> GetReadinessAsync([FromQuery] Guid examId, [FromQuery] Guid divisionId,
        [FromQuery] bool includeSubjectProgress = false)
    {
        return examResultAppService.GetReadinessAsync(examId, divisionId, includeSubjectProgress);
    }

    /// <summary>
    /// Generates (or regenerates) the result for an Exam + Division.
    /// </summary>
    [HttpPost("generate")]
    [Authorize(ShikshaMitraSubmodulePermissions.Academics.Examination_ResultCreation.Generate)]
    public async Task<ResultHeaderDto> GenerateAsync([FromBody] GenerateResultRequestDto input)
    {
        return await examResultAppService.GenerateAsync(input);
    }

    /// <summary>
    /// Publishes the result (Generated → Published).
    /// </summary>
    [HttpPost("publish")]
    [Authorize(ShikshaMitraSubmodulePermissions.Academics.Examination_ResultCreation.Publish)]
    public async Task<ResultHeaderDto> PublishAsync([FromBody] PublishResultRequestDto input)
    {
        return await examResultAppService.PublishAsync(input);
    }

    /// <summary>
    /// Freezes the result (Published → Frozen).
    /// </summary>
    [HttpPost("freeze")]
    [Authorize(ShikshaMitraSubmodulePermissions.Academics.Examination_ResultCreation.Freeze)]
    public async Task<ResultHeaderDto> FreezeAsync([FromBody] FreezeResultRequestDto input)
    {
        return await examResultAppService.FreezeAsync(input);
    }

    /// <summary>
    /// Returns aggregate analytics for a result header.
    /// </summary>
    [HttpGet("analytics")]
    [Authorize(ShikshaMitraSubmodulePermissions.Academics.Examination_ResultCreation.View)]
    public async Task<ResultAnalyticsDto> GetAnalyticsAsync([FromQuery] Guid resultHeaderId)
    {
        return await examResultAppService.GetAnalyticsAsync(resultHeaderId);
    }

    /// <summary>
    /// Returns the current result header for a given Exam + Division, or null if not generated.
    /// </summary>
    [HttpGet]
    [Authorize(ShikshaMitraSubmodulePermissions.Academics.Examination_ResultCreation.View)]
    public async Task<IActionResult> GetHeaderAsync([FromQuery] Guid examId, [FromQuery] Guid divisionId)
    {
        var result = await examResultAppService.GetHeaderAsync(examId, divisionId);
        return Ok(result);
    }

    /// <summary>
    /// Returns the details for viewing a specific student's result.
    /// </summary>
    [HttpGet("student-details")]
    [Authorize(ShikshaMitraSubmodulePermissions.Academics.Examination_ResultCreation.View)]
    public async Task<StudentResultViewDto> GetStudentResultDetailsAsync([FromQuery] Guid examId, [FromQuery] Guid studentId, [FromQuery] Guid? divisionId = null)
    {
        return await examResultAppService.GetStudentResultDetailsAsync(examId, studentId, divisionId);
    }

    [HttpGet("student-details/pdf")]
    [Authorize(ShikshaMitraSubmodulePermissions.Academics.Examination_ResultCreation.View)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> DownloadStudentResultPdfAsync([FromQuery] Guid examId, [FromQuery] Guid studentId, [FromQuery] Guid? divisionId = null) =>
        File(await examResultAppService.DownloadStudentResultPdfAsync(examId, studentId, divisionId), "application/pdf", "report-card.pdf");
    [HttpGet("students")]
    [Authorize(ShikshaMitraSubmodulePermissions.Academics.Examination_ResultCreation.View)]
    public Task<List<StudentResultListItemDto>> GetStudentResultsAsync([FromQuery] Guid examId, [FromQuery] Guid divisionId)
    {
        return examResultAppService.GetStudentResultsAsync(examId, divisionId);
    }
}
