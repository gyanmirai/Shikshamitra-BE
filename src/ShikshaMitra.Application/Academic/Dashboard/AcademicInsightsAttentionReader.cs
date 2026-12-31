using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Academic.Curriculum;
using ShikshaMitra.Academic.Timetable.Timetables;
using ShikshaMitra.TenantSettings.AcademicYears;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Academic.Dashboard;

[RemoteService(false)]
public class AcademicInsightsAttentionReader(DailyTimetableReader timetable,
    DailyTimetableLeaveCoverage leaveCoverage, LessonLogHeatmapAppService lessonLogs,
    AcademicInsightsMarksReviewReader marksReview, AcademicInsightsTeachingReader teaching,
    IRepository<AcademicYear, Guid> years) : ApplicationService
{
    internal async Task<AcademicInsightAttentionDto> ReadAsync(AcademicInsightsContext context, DateTime now,
        bool canReadTimetable, bool canReadLessonLogs, bool canReadMarks = false, bool canReadPlans = false)
    {
        var date = EffectiveTimetableDay.SchoolDate(now);
        if (!canReadTimetable && !canReadLessonLogs && !canReadMarks && !canReadPlans)
            return new(date, "unavailable", []);

        var day = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var input = context.Input;
        var year = await AsyncExecuter.FirstOrDefaultAsync((await years.GetQueryableAsync())
            .Where(year => year.TenantId == context.TenantId && year.Id == input.AcademicYearId)
            .Select(year => new { year.StartDate, year.EndDate }));
        if (year == null)
            return new(date, "unavailable", []);

        var hasDailyScope = (canReadTimetable || canReadLessonLogs) &&
            year.StartDate < day.AddDays(1) && year.EndDate >= day;
        var items = hasDailyScope
            ? await ReadDailyItemsAsync(context, date, now, canReadTimetable, canReadLessonLogs)
            : [];
        var review = canReadMarks
            ? await marksReview.ReadAsync(context, now, year.StartDate, year.EndDate)
            : null;
        var overduePlans = canReadPlans ? await teaching.CountOverdueLessonPlansAsync(context, now) : null;
        var status = hasDailyScope || review != null || overduePlans != null ? "ready" : "unavailable";
        return new(date, status, items, review, overduePlans);
    }

    private async Task<List<AcademicInsightAttentionItemDto>> ReadDailyItemsAsync(AcademicInsightsContext context,
        DateOnly date, DateTime now, bool canReadTimetable, bool canReadLessonLogs)
    {
        var counts = await ReadDailyCountsByDivisionAsync(context, date, now, canReadTimetable, canReadLessonLogs);
        var items = new List<AcademicInsightAttentionItemDto>(2);
        if (counts.Uncovered != null)
            items.Add(new("uncoveredPeriods", counts.Uncovered.Values.Sum()));
        if (counts.MissingLogs != null)
            items.Add(new("missingLessonLogs", counts.MissingLogs.Values.Sum()));
        return items;
    }

    internal async Task<(Dictionary<Guid, int>? Uncovered, Dictionary<Guid, int>? MissingLogs)> ReadDailyCountsByDivisionAsync(
        AcademicInsightsContext context, DateOnly date, DateTime now, bool canReadTimetable, bool canReadLessonLogs)
    {
        var input = context.Input;
        var schedule = await timetable.ReadLessonLogHeatmapAsync(new DailyTimetableInput
        {
            Date = date, AcademicYearId = input.AcademicYearId, AcademicMediumId = input.EducationMediumId,
            StandardId = input.StandardId, DivisionId = input.DivisionId
        }, context.TenantId);
        var allowedDivisions = context.DivisionIds.ToHashSet();
        var scopedSchedule = schedule.Where(row => allowedDivisions.Contains(row.DivisionId)).ToList();
        Dictionary<Guid, int>? uncovered = null;
        Dictionary<Guid, int>? missing = null;
        if (canReadTimetable)
        {
            uncovered = (await leaveCoverage.ApplyAsync(scopedSchedule, date)).GroupBy(row => row.DivisionId)
                .ToDictionary(group => group.Key, group => group.SelectMany(row => row.Periods)
                    .Count(period => period.Kind == "period" && period.End.UtcDateTime > now &&
                        (period.CoverageStatus == "uncovered" || period.CoverNeedsReview)));
        }

        if (canReadLessonLogs)
        {
            var heatmap = await lessonLogs.ReadFromScheduleAsync(new LessonLogPeriodsInput
            {
                Date = date, AcademicYearId = input.AcademicYearId, AcademicMediumId = input.EducationMediumId
            }, context.TenantId, scopedSchedule, now);
            var timetableDivisions = scopedSchedule.Where(row => row.TimetableId.HasValue)
                .GroupBy(row => row.TimetableId!.Value).ToDictionary(group => group.Key, group => group.First().DivisionId);
            missing = heatmap.Rows.SelectMany(row => row.Periods)
                .Where(period => period.Status == "missing" && timetableDivisions.ContainsKey(period.Key.TimetableId))
                .GroupBy(period => timetableDivisions[period.Key.TimetableId])
                .ToDictionary(group => group.Key, group => group.Count());
        }

        return (uncovered, missing);
    }
}
