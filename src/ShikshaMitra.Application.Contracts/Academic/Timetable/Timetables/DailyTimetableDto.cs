using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.Academic.Timetable.Timetables;

public interface IDailyTimetableAppService : IApplicationService
{
    Task<PagedResultDto<DailyTimetableRowDto>> GetAsync(DailyTimetableInput input);
}

public class DailyTimetableInput : PagedResultRequestDto
{
    public DateOnly Date { get; set; }
    public Guid AcademicYearId { get; set; }
    public Guid AcademicMediumId { get; set; }
    public Guid? StandardId { get; set; }
    public Guid? DivisionId { get; set; }
    public Guid? TeacherId { get; set; }
}

public record DailyTimetableRowDto(Guid StandardId, string StandardName, Guid DivisionId, string DivisionName,
    Guid? TimetableId, string DayType, string? DayTitle, IReadOnlyList<DailyTimetablePeriodDto> Periods);

public record DailyTimetableCoverDto(Guid Id, DateTimeOffset Start, DateTimeOffset End, string Status)
{
    public Guid? SubstituteTeacherId { get; init; }
}

public record DailyTimetablePeriodDto(Guid SlotId, Guid? SlotSubjectId, int? PeriodNumber,
    DateTimeOffset Start, DateTimeOffset End, string Kind)
{
    public Guid? SubjectId { get; init; }
    public string? SubjectName { get; init; }
    public Guid? ElectiveGroupId { get; init; }
    public Guid? OriginalTeacherId { get; init; }
    public string? OriginalTeacherName { get; init; }
    public Guid? EffectiveTeacherId { get; init; }
    public string? EffectiveTeacherName { get; init; }
    public Guid? RoomId { get; init; }
    public string? RoomName { get; init; }
    public string CoverageStatus { get; init; } = "scheduled";
    public Guid? SubstitutionId { get; init; }
    /// <summary>An assigned substitute can no longer take this period, so it needs another teacher.</summary>
    public bool CoverNeedsReview { get; init; }
    public IReadOnlyList<DailyTimetableCoverDto> Cover { get; init; } = [];
}
