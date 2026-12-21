using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Academic.Setup;
using ShikshaMitra.Academic.Timetable.Timetables;
using ShikshaMitra.Common;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Security.Permissions;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Academic.Curriculum;

[RemoteService(false)]
[Authorize(ShikshaMitraSubmodulePermissions.Academics.CurriculumManagement_LessonPlan.View)]
public class LessonLogHeatmapAppService(AcademicSetupAccess identity, AdminPermissionAccess admins,
    DailyTimetableReader timetable, IRepository<PeriodLessonLog, Guid> logs,
    IEmployeeLeaveRepository leaves, IEmployeeRepository employees,
    EmployeeReportingHierarchyReader reportingHierarchy) : ApplicationService, ILessonLogHeatmapAppService
{
    public async Task<LessonLogHeatmapDto> GetAsync(LessonLogHeatmapInput input)
    {
        var tenantId = await identity.RequireIdentityAsync();
        var userId = CurrentUser.Id!.Value;
        var reportees = await admins.IsAdminAsync(userId) ? null : await RequireReporteesAsync(tenantId, userId);

        var schedule = await timetable.ReadLessonLogHeatmapAsync(new DailyTimetableInput
        {
            Date = input.Date, AcademicYearId = input.AcademicYearId, AcademicMediumId = input.AcademicMediumId,
            StandardId = input.StandardId, DivisionId = input.DivisionId
        }, tenantId);
        return await ReadFromScheduleAsync(input, tenantId, schedule, Clock.Now.ToUniversalTime(), reportees);
    }

    private async Task<HashSet<Guid>> RequireReporteesAsync(Guid tenantId, Guid userId)
    {
        var links = await AsyncExecuter.ToListAsync((await employees.GetQueryableAsync())
            .Where(employee => employee.TenantId == tenantId && employee.UserId == userId)
            .Select(employee => new { employee.Id, employee.EmployeeStatusType }).Take(2));
        if (links.Count != 1 || links[0].EmployeeStatusType != EmployeeStatusType.Active)
            throw new AbpAuthorizationException();

        var reports = await reportingHierarchy.GetDescendantIdsAsync(links[0].Id);
        if (reports.Count == 0)
            throw new AbpAuthorizationException();
        return reports.ToHashSet();
    }

    internal async Task<LessonLogHeatmapDto> ReadFromScheduleAsync(LessonLogPeriodsInput input, Guid tenantId,
        IReadOnlyList<DailyTimetableRowDto> schedule, DateTime now, IReadOnlySet<Guid>? reportees = null)
    {
        var periods = (from division in schedule
                       where division.TimetableId.HasValue
                       from period in division.Periods
                       where period.SubjectId.HasValue
                       let key = new LessonLogPeriodKey(input.Date, division.TimetableId!.Value, period.SlotId,
                           period.SubjectId!.Value, period.OriginalTeacherId)
                       select new ScheduledPeriod(key, division.StandardName, division.DivisionName, period))
            .DistinctBy(period => period.Key).ToList();
        if (periods.Count == 0)
            return new(input.Date, []);

        var timetableIds = periods.Select(period => period.Key.TimetableId).Distinct().ToArray();
        var saved = await AsyncExecuter.ToListAsync((await logs.GetQueryableAsync())
            .Where(log => log.TenantId == tenantId && log.SchoolDate == input.Date &&
                log.AcademicYearId == input.AcademicYearId && log.AcademicMediumId == input.AcademicMediumId &&
                Enumerable.Contains(timetableIds, log.TimetableId))
            .Select(log => new { log.TimetableId, log.SlotId, log.SubjectId, log.ScheduledTeacherKey, log.TeacherId, log.IsSubstitution }));
        var savedByKey = saved.ToDictionary(log => (log.TimetableId, log.SlotId, log.SubjectId, log.ScheduledTeacherKey));

        var teacherIds = periods.SelectMany(item => new[] { item.Period.OriginalTeacherId, item.Period.EffectiveTeacherId })
            .OfType<Guid>().Concat(saved.Select(log => log.TeacherId))
            .Where(id => reportees == null || reportees.Contains(id)).Distinct().ToArray();
        if (teacherIds.Length == 0)
            return new(input.Date, []);

        var approved = await AsyncExecuter.ToListAsync((await leaves.GetQueryableAsync())
            .Where(leave => leave.TenantId == tenantId && leave.Status == EmployeeLeaveStatusType.Approved &&
                leave.StartDateOnly <= input.Date && leave.EndDateOnly >= input.Date &&
                Enumerable.Contains(teacherIds, leave.EmployeeId))
            .Select(leave => new ApprovedLessonLeave(
                leave.EmployeeId, leave.HalfDay, leave.HalfDaySession,
                leave.ShiftHalf.HasValue || leave.ApprovedLeaveStart.HasValue || leave.ApprovedLeaveEnd.HasValue ||
                leave.ApprovedExpectedWorkStart.HasValue || leave.ApprovedExpectedWorkEnd.HasValue ||
                leave.ApprovedSchoolTimeZoneId != null || leave.ApprovedShiftAssignmentId.HasValue,
                leave.StartDateOnly, leave.EndDateOnly, leave.ApprovedLeaveStart, leave.ApprovedLeaveEnd)));
        var fullDays = approved.Where(leave => !leave.Marked && !leave.HalfDay).Select(leave => leave.EmployeeId).ToHashSet();
        var halfDays = approved.Where(leave => !leave.Marked && leave.HalfDay).ToLookup(leave => leave.EmployeeId, leave => leave.Session);
        var recordedWindows = approved.Where(leave => leave.Marked).ToLookup(leave => leave.EmployeeId);
        var schoolNoon = EffectiveTimetableDay.At(input.Date, new TimeOnly(12, 0));
        var staff = await AsyncExecuter.ToListAsync((await employees.GetQueryableAsync())
            .Where(employee => employee.TenantId == tenantId && Enumerable.Contains(teacherIds, employee.Id))
            .Select(employee => new { employee.Id, employee.FirstName, employee.LastName }));
        var names = staff.ToDictionary(employee => employee.Id, employee =>
            string.Join(' ', new[] { employee.FirstName, employee.LastName }
                .Where(part => !string.IsNullOrWhiteSpace(part))));

        var cells = new List<(Guid TeacherId, LessonLogHeatmapPeriodDto Period)>();
        foreach (var item in periods)
        {
            var (key, _, _, period) = item;
            var isCover = period.CoverageStatus == "substituted";
            var originalId = period.OriginalTeacherId;
            var assignedId = isCover ? period.EffectiveTeacherId : originalId;
            var logKey = (key.TimetableId, key.SlotId, key.SubjectId, key.ScheduledTeacherId ?? Guid.Empty);
            var logged = savedByKey.GetValueOrDefault(logKey);

            if (logged != null)
            {
                if (reportees == null || reportees.Contains(logged.TeacherId))
                    cells.Add((logged.TeacherId, item.Cell("logged", null, logged.IsSubstitution)));
            }
            else if (assignedId.HasValue && (reportees == null || reportees.Contains(assignedId.Value)))
            {
                var excuseReason = fullDays.Contains(assignedId.Value) ? "approvedLeave" : null;
                string? coverageReviewReason = null;
                if (excuseReason == null && recordedWindows.Contains(assignedId.Value))
                {
                    foreach (var leave in recordedWindows[assignedId.Value])
                    {
                        if (!leave.HalfDay || leave.StartDate != input.Date || leave.EndDate != input.Date ||
                            leave.Start is not TimeOnly start || leave.End is not TimeOnly end || end <= start)
                        {
                            coverageReviewReason = "approvedLeaveIntervalUnavailable";
                            break;
                        }

                        var periodStart = TimeOnly.FromDateTime(period.Start.DateTime);
                        var periodEnd = TimeOnly.FromDateTime(period.End.DateTime);
                        if (start <= periodStart && end >= periodEnd)
                        {
                            excuseReason = "approvedLeave";
                            coverageReviewReason = null;
                            break;
                        }

                        if (start < periodEnd && end > periodStart)
                            coverageReviewReason = "approvedLeavePartialOverlap";
                    }
                }
                else if (excuseReason == null)
                {
                    var sessions = halfDays[assignedId.Value];
                    if (period.End <= schoolNoon && sessions.Contains(LeaveHalfDaySession.Morning))
                        excuseReason = "approvedMorningLeave";
                    else if (period.Start >= schoolNoon && sessions.Contains(LeaveHalfDaySession.Afternoon))
                        excuseReason = "approvedAfternoonLeave";
                }
                var status = excuseReason != null ? "excused" : UnloggedStatus(period, names.ContainsKey(assignedId.Value), now);
                cells.Add((assignedId.Value, item.Cell(status, excuseReason, isCover, coverageReviewReason)));
            }

            if (isCover && originalId is Guid teacherId && teacherId != assignedId && teacherId != logged?.TeacherId &&
                (reportees == null || reportees.Contains(teacherId)))
                cells.Add((teacherId, item.Cell("excused", "confirmedSubstitution", false)));
        }

        var rows = cells.GroupBy(cell => cell.TeacherId).Select(teacher =>
            new LessonLogHeatmapRowDto(teacher.Key, names.GetValueOrDefault(teacher.Key),
                halfDays.Contains(teacher.Key) || recordedWindows[teacher.Key].Any(leave => leave.HalfDay),
                teacher.Select(cell => cell.Period).OrderBy(period => period.Start).ThenBy(period => period.PeriodNumber)
                    .ThenBy(period => period.StandardName).ThenBy(period => period.DivisionName).ThenBy(period => period.Key.SubjectId)
                    .ToList(), !recordedWindows.Contains(teacher.Key) && halfDays[teacher.Key].Contains(null)))
            .OrderBy(row => row.TeacherName, StringComparer.OrdinalIgnoreCase).ThenBy(row => row.TeacherId).ToList();
        return new(input.Date, rows);
    }

    private static string UnloggedStatus(DailyTimetablePeriodDto period, bool teacherResolved, DateTime now) =>
        period.CoverageStatus == "partialCover" || !period.EffectiveTeacherId.HasValue || !teacherResolved
            ? "unavailable"
            : period.End.UtcDateTime > now ? "upcoming" : "missing";

    private sealed record ScheduledPeriod(LessonLogPeriodKey Key, string StandardName, string DivisionName,
        DailyTimetablePeriodDto Period)
    {
        public LessonLogHeatmapPeriodDto Cell(string status, string? excuseReason, bool isSubstitution, string? reviewReason = null) =>
            new(Key, StandardName, DivisionName, Period.SubjectName, Period.PeriodNumber, Period.Start, Period.End,
                status, excuseReason, isSubstitution, reviewReason);
    }

    private sealed record ApprovedLessonLeave(Guid EmployeeId, bool HalfDay, LeaveHalfDaySession? Session,
        bool Marked, DateOnly StartDate, DateOnly EndDate, TimeOnly? Start, TimeOnly? End);
}
