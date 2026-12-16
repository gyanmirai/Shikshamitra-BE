using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.Academic.Curriculum;
using ShikshaMitra.Constants.Permissions;

namespace ShikshaMitra.Controllers.Academic.Curriculum;

[ApiController]
[Authorize(ShikshaMitraSubmodulePermissions.Academics.CurriculumManagement_LessonPlan.View)]
[Route("api/academic/curriculum/lesson-logs")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class LessonLogPeriodsController(ILessonLogPeriodsAppService lessonLogs, ILessonLogHeatmapAppService heatmap)
    : ShikshaMitraController
{
    [HttpGet("my-periods")]
    public Task<LessonLogPeriodsDto> GetMyPeriodsAsync([FromQuery] LessonLogPeriodsInput input) =>
        lessonLogs.GetMyPeriodsAsync(input);

    [HttpGet("heatmap")]
    public Task<LessonLogHeatmapDto> GetHeatmapAsync([FromQuery] LessonLogHeatmapInput input) =>
        heatmap.GetAsync(input);

    [HttpPost]
    [Authorize(ShikshaMitraSubmodulePermissions.Academics.CurriculumManagement_LessonPlan.Add)]
    public async Task<ActionResult<SavedLessonLogDto>> SaveAsync([FromBody] SaveLessonLogInput input) =>
        StatusCode(StatusCodes.Status201Created, await lessonLogs.SaveAsync(input));
}
