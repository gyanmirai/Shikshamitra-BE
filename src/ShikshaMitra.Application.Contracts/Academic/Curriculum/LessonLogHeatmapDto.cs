using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.Academic.Curriculum;

public interface ILessonLogHeatmapAppService : IApplicationService
{
    Task<LessonLogHeatmapDto> GetAsync(LessonLogHeatmapInput input);
}

public class LessonLogHeatmapInput : LessonLogPeriodsInput
{
    public Guid? StandardId { get; set; }
    public Guid? DivisionId { get; set; }
}

public record LessonLogHeatmapDto(DateOnly Date, IReadOnlyList<LessonLogHeatmapRowDto> Rows);

public record LessonLogHeatmapRowDto(Guid TeacherId, string? TeacherName, bool ApprovedHalfDayLeave,
    IReadOnlyList<LessonLogHeatmapPeriodDto> Periods, bool HasUnspecifiedHalfDayLeave = false);

public record LessonLogHeatmapPeriodDto(LessonLogPeriodKey Key, string StandardName, string DivisionName,
    string? SubjectName, int? PeriodNumber, DateTimeOffset Start, DateTimeOffset End, string Status,
    string? ExcuseReason, bool IsSubstitution, string? LeaveCoverageReviewReason = null);
