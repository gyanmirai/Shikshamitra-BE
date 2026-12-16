using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Threading.Tasks;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.Academic.Curriculum;

public interface ILessonLogPeriodsAppService : IApplicationService
{
    Task<LessonLogPeriodsDto> GetMyPeriodsAsync(LessonLogPeriodsInput input);
    Task<SavedLessonLogDto> SaveAsync(SaveLessonLogInput input);
}

public class LessonLogPeriodsInput
{
    public DateOnly Date { get; set; }
    public Guid AcademicYearId { get; set; }
    public Guid AcademicMediumId { get; set; }
}

public record LessonLogPeriodKey(DateOnly Date, Guid TimetableId, Guid SlotId, Guid SubjectId, Guid? ScheduledTeacherId);

public record LessonLogPeriodDto(LessonLogPeriodKey Key, Guid StandardId, string StandardName,
    Guid DivisionId, string DivisionName, string? SubjectName, int? PeriodNumber, DateTimeOffset Start,
    DateTimeOffset End, bool IsSubstitution)
{
    public bool IsLogged { get; init; }
    public bool CanLog { get; init; }
}

public record LessonLogPeriodsDto(DateOnly Date, IReadOnlyList<LessonLogPeriodDto> Periods);

public class SaveLessonLogInput
{
    public Guid AcademicYearId { get; set; }
    public Guid AcademicMediumId { get; set; }

    [Required]
    public LessonLogPeriodKey PeriodKey { get; set; } = null!;

    public bool ClassConducted { get; set; }

    [StringLength(PeriodLessonLogRules.TopicMaxLength)]
    public string? TopicCovered { get; set; }

    [StringLength(PeriodLessonLogRules.ReasonMaxLength)]
    public string? MissedReason { get; set; }

    [StringLength(PeriodLessonLogRules.NotesMaxLength)]
    public string? Notes { get; set; }
}

public record SavedLessonLogDto(Guid Id, LessonLogPeriodKey PeriodKey, bool ClassConducted, string? TopicCovered,
    string? MissedReason, string? Notes, DateTimeOffset SavedAt);
