using System;
using System.Collections.Generic;

namespace ShikshaMitra.Academic.Dashboard;

public class AcademicTeachingWeekInput : AcademicInsightsInput
{
    public DateOnly? WeekOf { get; set; }
}

public record AcademicTeachingWeekDto(DateOnly WeekStart, DateOnly WeekEnd, DateOnly LogDate,
    DateOnly? PreviousWeek, DateOnly? NextWeek, IReadOnlyList<AcademicTeachingClassDto> Classes);

public record AcademicTeachingClassDto(Guid StandardId, string ClassName, IReadOnlyList<AcademicTeachingDayDto> Days);

public record AcademicTeachingDayDto(DateOnly Date, int Planned, int Taught);
