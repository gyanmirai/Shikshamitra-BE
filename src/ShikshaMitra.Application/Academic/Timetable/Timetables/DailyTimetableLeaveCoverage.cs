using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Academic.Timetable.Substitutions;
using ShikshaMitra.HR.AttendanceAndLeaves;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.Academic.Timetable.Timetables;

/// <summary>
/// Applies approved leave to timetable rows for staff planning. Lesson-log readers use the
/// unmodified rows because they already have their own leave rules.
/// </summary>
public class DailyTimetableLeaveCoverage(ApprovedLeaveAbsenceReader leave) : ITransientDependency
{
    internal async Task<List<DailyTimetableRowDto>> ApplyAsync(IReadOnlyCollection<DailyTimetableRowDto> rows, DateOnly date)
    {
        var teacherIds = rows.SelectMany(row => row.Periods)
            .SelectMany(period => period.Cover.Select(cover => cover.SubstituteTeacherId)
                .Concat([period.OriginalTeacherId, period.EffectiveTeacherId])).OfType<Guid>().Distinct().ToArray();
        var absences = await leave.ReadAsync(date, date, teacherIds);
        return rows.Select(row => row with { Periods = row.Periods.Select(Apply).ToList() }).ToList();

        DailyTimetablePeriodDto Apply(DailyTimetablePeriodDto period)
        {
            if (period.CoverageStatus == "substituted")
                return IsAway(period.EffectiveTeacherId, period.Start, period.End) ? period with { CoverNeedsReview = true } : period;
            // Partial cover and cover awaiting acknowledgement also stop working when that substitute goes on leave.
            if (period.Cover.Any(cover => IsActive(cover) && IsAway(cover.SubstituteTeacherId, cover.Start, cover.End)))
                period = period with { CoverNeedsReview = true };
            if (!IsAway(period.OriginalTeacherId, period.Start, period.End)) return period;
            return period with
            {
                CoverageStatus = period.CoverageStatus == "scheduled" ? "uncovered" : period.CoverageStatus,
                EffectiveTeacherId = null,
                EffectiveTeacherName = null
            };
        }

        bool IsAway(Guid? teacherId, DateTimeOffset start, DateTimeOffset end) => absences.IsAway(teacherId, date,
            TimeOnly.FromDateTime(start.DateTime), TimeOnly.FromDateTime(end.DateTime));

        static bool IsActive(DailyTimetableCoverDto cover) =>
            cover.Status is "confirmed" or nameof(SubstitutionStatus.Assigned) or nameof(SubstitutionStatus.WaitingAck);
    }
}
