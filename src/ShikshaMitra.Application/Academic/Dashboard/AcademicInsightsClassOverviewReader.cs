using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using ShikshaMitra.Academic.Timetable.Timetables;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.TenantSettings.AcademicYears;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.Domain.Repositories;
using P = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Academics;

namespace ShikshaMitra.Academic.Dashboard;

[RemoteService(false)]
public class AcademicInsightsClassOverviewReader(IPermissionChecker permissions, AcademicInsightsTeachingReader teaching,
    AcademicInsightsStudentReader students, AcademicInsightsTaskReader tasks, AcademicInsightsAttentionReader attention,
    AcademicInsightsMarksReviewReader marksReview, IRepository<AcademicYear, Guid> years) : ApplicationService
{
    internal async Task<AcademicClassOverviewDto> ReadAsync(AcademicInsightsContext context, DateTime now, bool isAdmin)
    {
        var year = await AsyncExecuter.FirstOrDefaultAsync((await years.GetQueryableAsync())
            .Where(x => x.Id == context.Input.AcademicYearId && x.TenantId == context.TenantId)
            .Select(x => new { x.StartDate, x.EndDate }));
        if (year == null)
            throw new BusinessException("Academic:Insights:InvalidContext");

        var date = EffectiveTimetableDay.SchoolDate(now);
        var week = AcademicTeachingWeek.Resolve(null, date, DateOnly.FromDateTime(year.StartDate), DateOnly.FromDateTime(year.EndDate));
        var rows = context.Divisions.OrderBy(x => x.StandardName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.StandardId).ThenBy(x => x.DivisionName, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Id)
            .Select(x => new AcademicClassOverviewRowDto
            {
                StandardId = x.StandardId,
                StandardName = x.StandardName,
                DivisionId = x.Id,
                DivisionName = x.DivisionName
            }).ToList();
        if (rows.Count == 0)
            return new(date, week.WeekStart, week.WeekEnd, rows);

        var mappingPermission = ShikshaMitraSubmodulePermissions.ClassManagement.ClassTeacherAssignment.View;
        var grants = (await permissions.IsGrantedAsync([
            mappingPermission, P.CurriculumManagement_ChapterManagement.View, P.Timetable_TimetableManagement.View,
            P.CurriculumManagement_LessonPlan.View, P.HomeworkAndAssignment_LearningTasks.View,
            P.HomeworkAndAssignment_AssessmentAndFeedback.View, P.Examination_RecordMarks.View])).Result;
        bool Granted(string permission) => grants.TryGetValue(permission, out var grant) && grant == PermissionGrantResult.Granted;
        var canReadTimetable = Granted(P.Timetable_TimetableManagement.View);
        var canReadPlans = Granted(P.CurriculumManagement_LessonPlan.View);
        var canReadLogs = canReadPlans && isAdmin;

        await ReadMetricAsync(Granted(mappingPermission), "classrooms", async () =>
        {
            var mapped = await teaching.ReadMappedDivisionIdsAsync(context);
            foreach (var row in rows)
                row.TeacherMapped = mapped.Contains(row.DivisionId);
        });

        // Student Academic 360 uses Dashboard View and StudentScope, as in the existing insights reader.
        await ReadMetricAsync(true, "student360", async () =>
            ApplyCounts(rows, await students.ReadEnrolledStudentsByDivisionAsync(context), (row, count) => row.EnrolledStudents = count));

        await ReadMetricAsync(Granted(P.CurriculumManagement_ChapterManagement.View), "curriculum", async () =>
        {
            var progress = await teaching.ReadProgressByDivisionAsync(context);
            foreach (var row in rows)
            {
                if (progress.TryGetValue(row.DivisionId, out var recorded))
                {
                    row.RecordedProgress = recorded.Average;
                    row.RecordedProgressRecordCount = recorded.Count;
                }
                else
                    row.RecordedProgressRecordCount = 0;
            }
        });

        await ReadMetricAsync(canReadTimetable, "timetable", async () =>
        {
            var counts = await teaching.ReadTimetableCountsByDivisionAsync(context);
            ApplyCounts(rows, counts.Saved, (row, count) => row.SavedTimetables = count);
            ApplyCounts(rows, counts.Entries, (row, count) => row.WeeklyEntries = count);
        });

        await ReadMetricAsync(canReadPlans, "lesson", async () =>
        {
            var counts = await teaching.ReadPlanCountsByDivisionAsync(context, now);
            foreach (var row in rows)
            {
                var count = counts.GetValueOrDefault(row.DivisionId);
                row.SavedLessonPlans = count.Saved;
                row.OverdueLessonPlans = count.Overdue;
            }
        });

        await ReadMetricAsync(Granted(P.HomeworkAndAssignment_LearningTasks.View), "tasks", async () =>
            ApplyCounts(rows, await tasks.ReadPublishedSchedulesByDivisionAsync(context), (row, count) => row.PublishedTaskSchedules = count));

        await ReadMetricAsync(Granted(P.HomeworkAndAssignment_AssessmentAndFeedback.View), "evaluation", async () =>
            ApplyCounts(rows, await tasks.ReadSubmissionsWithoutRecordedReviewByDivisionAsync(context),
                (row, count) => row.SubmissionsWithoutRecordedReview = count));

        var day = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        await ReadMetricAsync((canReadTimetable || canReadLogs) && year.StartDate < day.AddDays(1) && year.EndDate >= day, "daily", async () =>
        {
            var counts = await attention.ReadDailyCountsByDivisionAsync(context, date, now, canReadTimetable, canReadLogs);
            if (counts.Uncovered != null)
                ApplyCounts(rows, counts.Uncovered, (row, count) => row.UncoveredPeriods = count);
            if (counts.MissingLogs != null)
                ApplyCounts(rows, counts.MissingLogs, (row, count) => row.MissingLessonLogs = count);
        });

        await ReadMetricAsync(Granted(P.Examination_RecordMarks.View), "marks-review", async () =>
            ApplyCounts(rows, await marksReview.ReadCountsByDivisionAsync(context, now, year.StartDate, year.EndDate),
                (row, count) => row.MarksAwaitingReview = count));

        return new(date, week.WeekStart, week.WeekEnd, rows);
    }

    private static void ApplyCounts(IEnumerable<AcademicClassOverviewRowDto> rows, IReadOnlyDictionary<Guid, int> counts,
        Action<AcademicClassOverviewRowDto, int> assign)
    {
        foreach (var row in rows)
            assign(row, counts.GetValueOrDefault(row.DivisionId));
    }

    private async Task ReadMetricAsync(bool permitted, string key, Func<Task> read)
    {
        if (!permitted)
            return;
        try
        {
            await read();
        }
        catch (Exception error) when (AcademicInsightsSectionAccess.IsTechnicalFailure(error))
        {
            Logger.LogWarning(error, "Academic class overview metric {MetricKey} could not be loaded.", key);
        }
    }
}
