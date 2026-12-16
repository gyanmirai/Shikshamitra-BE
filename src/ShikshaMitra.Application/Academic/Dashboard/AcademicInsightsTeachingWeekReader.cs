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
public class AcademicInsightsTeachingWeekReader(AcademicInsightsTeachingReader teaching,
    IRepository<PeriodLessonLog, Guid> logs, IRepository<AcademicYear, Guid> years) : ApplicationService
{
    internal async Task<AcademicTeachingWeekDto> ReadAsync(AcademicInsightsContext context, DateOnly? weekOf, DateTime now)
    {
        var week = await ReadWindowAsync(context, weekOf, now);
        var plans = await ReadPlansAsync(context, week);
        var schoolOffsetMinutes = EffectiveTimetableDay.At(week.FirstDay, TimeOnly.MinValue).Offset.TotalMinutes;
        var planned = await AsyncExecuter.ToListAsync(plans
            .GroupBy(plan => new { plan.StandardId, Day = plan.PlannedDate.AddMinutes(schoolOffsetMinutes).Date })
            .Select(group => new { group.Key.StandardId, group.Key.Day, Count = group.Count() }));
        var divisionIds = context.DivisionIds;
        var scope = context.Input;
        var taught = await AsyncExecuter.ToListAsync((await logs.GetQueryableAsync())
            .Where(log => log.TenantId == context.TenantId && log.AcademicYearId == scope.AcademicYearId &&
                log.AcademicMediumId == scope.EducationMediumId && Enumerable.Contains(divisionIds, log.DivisionId) &&
                log.SchoolDate >= week.FirstDay && log.SchoolDate <= week.LastDay && log.ClassConducted)
            .GroupBy(log => new { log.StandardId, log.SchoolDate })
            .Select(group => new { group.Key.StandardId, group.Key.SchoolDate, Count = group.Count() }));
        var plannedCounts = planned.ToDictionary(row => (row.StandardId, DateOnly.FromDateTime(row.Day)), row => row.Count);
        var taughtCounts = taught.ToDictionary(row => (row.StandardId, row.SchoolDate), row => row.Count);
        var days = Enumerable.Range(0, week.LastDay.DayNumber - week.FirstDay.DayNumber + 1).Select(week.FirstDay.AddDays).ToArray();
        var classes = context.Divisions.DistinctBy(division => division.StandardId)
            .OrderBy(division => division.StandardName, StringComparer.OrdinalIgnoreCase).ThenBy(division => division.StandardId)
            .Select(division => new AcademicTeachingClassDto(division.StandardId, division.StandardName,
                days.Select(date => new AcademicTeachingDayDto(date,
                    plannedCounts.GetValueOrDefault((division.StandardId, date)),
                    taughtCounts.GetValueOrDefault((division.StandardId, date)))).ToList())).ToList();
        return new(week.WeekStart, week.WeekEnd, week.LogDate, week.PreviousWeek, week.NextWeek, classes);
    }

    internal async Task<IQueryable<LessonPlan>> ReadPlansAsync(AcademicInsightsContext context, AcademicTeachingWeek window)
    {
        var start = EffectiveTimetableDay.At(window.FirstDay, TimeOnly.MinValue).UtcDateTime;
        var end = EffectiveTimetableDay.At(window.LastDay.AddDays(1), TimeOnly.MinValue).UtcDateTime;
        return (await teaching.ReadScopedLessonPlansAsync(context)).Where(plan =>
            plan.PlannedDate >= start && plan.PlannedDate < end && plan.Status != LessonPlanStatus.Rejected);
    }

    internal async Task<AcademicTeachingWeek> ReadWindowAsync(AcademicInsightsContext context, DateOnly? weekOf, DateTime now)
    {
        var yearId = context.Input.AcademicYearId;
        var year = await AsyncExecuter.FirstOrDefaultAsync((await years.GetQueryableAsync())
            .Where(year => year.Id == yearId && year.TenantId == context.TenantId)
            .Select(year => new { year.StartDate, year.EndDate }));
        if (year is null) throw new BusinessException("Academic:Insights:InvalidContext");
        return AcademicTeachingWeek.Resolve(weekOf, EffectiveTimetableDay.SchoolDate(now),
            DateOnly.FromDateTime(year.StartDate), DateOnly.FromDateTime(year.EndDate));
    }
}

internal sealed record AcademicTeachingWeek(DateOnly WeekStart, DateOnly WeekEnd, DateOnly FirstDay, DateOnly LastDay,
    DateOnly LogDate, DateOnly? PreviousWeek, DateOnly? NextWeek)
{
    internal static AcademicTeachingWeek Resolve(DateOnly? weekOf, DateOnly today, DateOnly first, DateOnly last)
    {
        var start = Monday(weekOf ?? Clamp(today, first, last));
        if (start < Monday(first) || start > Monday(last))
            throw new BusinessException("Academic:Insights:InvalidContext");
        var end = start.AddDays(6);
        var firstDay = start < first ? first : start;
        var lastDay = end > last ? last : end;
        return new(start, end, firstDay, lastDay, Clamp(today, firstDay, lastDay),
            start > first ? start.AddDays(-7) : null, end < last ? start.AddDays(7) : null);
    }

    private static DateOnly Monday(DateOnly date) => date.AddDays(-(((int)date.DayOfWeek + 6) % 7));
    private static DateOnly Clamp(DateOnly date, DateOnly first, DateOnly last) => date < first ? first : date > last ? last : date;
}
