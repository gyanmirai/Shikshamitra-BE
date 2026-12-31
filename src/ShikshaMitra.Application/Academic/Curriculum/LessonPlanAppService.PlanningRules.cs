using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Academic.Calendar;
using ShikshaMitra.Academic.ClassTeacher;
using ShikshaMitra.Academic.Curriculum.Settings;
using ShikshaMitra.Academic.HomeworkAssignment;
using ShikshaMitra.Academic.Notifications;
using ShikshaMitra.Academic.Timetable;
using ShikshaMitra.Academic.Timetable.Timetables;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.TenantSettings.Standards;
using ShikshaMitra.TenantSettings.EducationBoards;
using Volo.Abp;
using Volo.Abp.Authorization;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.Uow;
using Volo.Abp.Users;
using ClassTeacherAssignment = ShikshaMitra.Academic.ClassTeacher.ClassTeacher;

namespace ShikshaMitra.Academic.Curriculum;

public partial class LessonPlanAppService
{
    private async Task EnsureLessonPlanCanBeCreatedForLocalDateAsync(
        Guid teacherId,
        DateTime localDate,
        Guid standardId,
        Guid divisionId)
    {
        var insight = await ResolveLessonPlanInsightAsync(teacherId, localDate.Date, standardId, divisionId);
        if (insight.BlocksPlanCreation)
        {
            throw new UserFriendlyException(insight.Message ?? "Lesson plan creation is blocked for this date.");
        }
    }

    private async Task EnsureTeacherDiaryAllowedAsync(LessonPlan plan, CreateUpdateTeacherDiaryDto input)
    {
        if (plan.Status != LessonPlanStatus.Approved)
        {
            throw new UserFriendlyException("Teacher diary can be submitted only against an approved lesson plan.");
        }

        if (input.LessonPlanId != plan.Id)
        {
            throw new UserFriendlyException("Teacher diary lesson plan does not match the selected plan.");
        }

        if (input.IsBackdated && string.IsNullOrWhiteSpace(input.BackdatedReason))
        {
            throw new UserFriendlyException("Backdated teacher diary requires a reason.");
        }

        if (!input.ClassConducted && string.IsNullOrWhiteSpace(input.MissedReason))
        {
            throw new UserFriendlyException("Missed reason is required when class was not conducted.");
        }

        if (input.ClassConducted && string.IsNullOrWhiteSpace(input.ActualTopicCovered))
        {
            throw new UserFriendlyException("Actual topic covered is required when class was conducted.");
        }

        // Equivalent offset and UTC payloads must be checked against the same school day.
        // Taking the UTC date directly turns midnight in India into the previous day.
        var actualLocalDate = LessonPlanCalendarDate.FromStoredInstant(input.ActualDate.UtcDateTime);
        var calendarInsight = await ResolveLessonPlanInsightAsync(plan.TeacherId, actualLocalDate, plan.StandardId, plan.DivisionId);
        if (calendarInsight.BlocksPlanCreation && !input.IsBackdated)
        {
            throw new UserFriendlyException(calendarInsight.Message ?? "Teacher diary cannot be submitted for this date.");
        }
    }

    private async Task EnsureUniqueLessonPlanAsync(
        Guid teacherId,
        DateTime plannedDate,
        string topic,
        Guid? timetableSlotId,
        Guid? excludedLessonPlanId = null)
    {
        var normalizedTopic = NormalizeLessonTopic(topic);
        var query = await lessonPlanRepository.GetQueryableAsync();
        var sameDayPlans = await AsyncExecuter.ToListAsync(
            query.Where(plan =>
                plan.TeacherId == teacherId &&
                plan.PlannedDate.Date == plannedDate.Date &&
                plan.Status != LessonPlanStatus.Rejected &&
                (!excludedLessonPlanId.HasValue || plan.Id != excludedLessonPlanId.Value))
        );

        var duplicateTopicExists = !string.IsNullOrWhiteSpace(normalizedTopic) &&
            sameDayPlans.Any(plan => NormalizeLessonTopic(plan.Topic) == normalizedTopic);

        if (duplicateTopicExists)
        {
            throw new UserFriendlyException(
                "A lesson plan with the same topic already exists for this teacher on this date.");
        }

        if (timetableSlotId.HasValue && timetableSlotId.Value != Guid.Empty)
        {
            var duplicateSlotExists = sameDayPlans.Any(plan => plan.TimetableSlotId == timetableSlotId.Value);
            if (duplicateSlotExists)
            {
                throw new UserFriendlyException(
                    "A lesson plan already exists for this teacher and timetable period on this date.");
            }
        }
    }

    private async Task EnsureChapterMatchesPlanTargetAsync(Guid chapterId, Guid standardId, Guid subjectId)
    {
        var chapter = await chapterRepository.FindAsync(chapterId)
            ?? throw new UserFriendlyException("Selected chapter is invalid.");

        var assignedSubject = await assignedSubjectRepository.FindAsync(chapter.AssignedSubjectId);
        if (assignedSubject == null ||
            assignedSubject.StandardId != standardId ||
            assignedSubject.SubjectId != subjectId)
        {
            throw new UserFriendlyException("Selected chapter does not belong to the selected class and subject.");
        }
    }

    private static string NormalizeLessonTopic(string? topic)
    {
        if (string.IsNullOrWhiteSpace(topic))
        {
            return string.Empty;
        }

        return string.Join(' ', topic.Trim().ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    private async Task<Guid> ResolveTimelineTeacherIdAsync(Guid? teacherId)
    {
        if (teacherId.HasValue && teacherId.Value != Guid.Empty)
        {
            return teacherId.Value;
        }

        var currentUserId = CurrentUser.GetId();
        var employee = await employeeRepository.FirstOrDefaultAsync(x => x.UserId == currentUserId);
        return employee?.Id ?? currentUserId;
    }

    private static TimetableDayOfWeek? ToTimetableDay(DayOfWeek dayOfWeek) => dayOfWeek switch
    {
        DayOfWeek.Monday => TimetableDayOfWeek.Monday,
        DayOfWeek.Tuesday => TimetableDayOfWeek.Tuesday,
        DayOfWeek.Wednesday => TimetableDayOfWeek.Wednesday,
        DayOfWeek.Thursday => TimetableDayOfWeek.Thursday,
        DayOfWeek.Friday => TimetableDayOfWeek.Friday,
        DayOfWeek.Saturday => TimetableDayOfWeek.Saturday,
        _ => null
    };

    private async Task<Dictionary<Guid, LessonPlanInsight>> LoadLessonPlanInsightsAsync(IReadOnlyCollection<LessonPlan> plans)
    {
        if (plans.Count == 0)
        {
            return new Dictionary<Guid, LessonPlanInsight>();
        }

        var dates = plans.ToDictionary(plan => plan.Id, plan => LessonPlanCalendarDate.FromStoredInstant(plan.PlannedDate).Date);
        var startDate = dates.Values.Min();
        var endDate = dates.Values.Max();
        var startDateOnly = DateOnly.FromDateTime(startDate);
        var endDateOnly = DateOnly.FromDateTime(endDate);
        var teacherIds = plans.Select(plan => plan.TeacherId).Distinct().ToList();
        var standardIds = plans.Select(plan => plan.StandardId).Distinct().ToList();
        var divisionIds = plans.Select(plan => plan.DivisionId).Distinct().ToList();
        var leaves = await employeeLeaveRepository.GetListAsync(leave =>
            teacherIds.Contains(leave.EmployeeId) && leave.Status == EmployeeLeaveStatusType.Approved &&
            leave.StartDateOnly <= endDateOnly && leave.EndDateOnly >= startDateOnly);
        var calendarDays = await calendarDayRepository.GetListAsync(day =>
            day.Date.Date >= startDate && day.Date.Date <= endDate && day.Status == CalendarDayStatus.Active &&
            (day.AppliesToAll ||
             (day.StandardId.HasValue && standardIds.Contains(day.StandardId.Value)) ||
             (day.DivisionId.HasValue && divisionIds.Contains(day.DivisionId.Value))));
        var leavesByTeacher = leaves.ToLookup(leave => leave.EmployeeId);
        var calendarDaysByDate = calendarDays.ToLookup(day => day.Date.Date);

        return plans.ToDictionary(plan => plan.Id, plan =>
        {
            var date = dates[plan.Id];
            var dateOnly = DateOnly.FromDateTime(date);
            var approvedLeave = leavesByTeacher[plan.TeacherId]
                .Where(leave => leave.StartDateOnly <= dateOnly && leave.EndDateOnly >= dateOnly)
                .OrderByDescending(leave => leave.HalfDay)
                .FirstOrDefault();
            if (approvedLeave != null)
            {
                return CreateLeaveInsight(approvedLeave);
            }

            var calendarDay = calendarDaysByDate[date]
                .Where(day => day.AppliesToAll ||
                    (day.StandardId == plan.StandardId && (!day.DivisionId.HasValue || day.DivisionId == plan.DivisionId)) ||
                    (day.DivisionId == plan.DivisionId && !day.StandardId.HasValue))
                .OrderByDescending(day => day.DayType)
                .FirstOrDefault(day => day.DayType != DayType.WorkingDay);
            return CreateCalendarInsight(calendarDay);
        });
    }

    private async Task<LessonPlanInsight> ResolveLessonPlanInsightAsync(
        Guid teacherId,
        DateTime date,
        Guid standardId,
        Guid divisionId)
    {
        var dateOnly = DateOnly.FromDateTime(date.Date);
        var approvedLeave = (await employeeLeaveRepository.GetListAsync(x =>
                x.EmployeeId == teacherId &&
                x.Status == EmployeeLeaveStatusType.Approved &&
                x.StartDateOnly <= dateOnly &&
                x.EndDateOnly >= dateOnly))
            .OrderByDescending(x => x.HalfDay)
            .FirstOrDefault();

        if (approvedLeave != null)
        {
            return CreateLeaveInsight(approvedLeave);
        }

        var calendarDay = (await calendarDayRepository.GetListAsync(x =>
                x.Date.Date == date.Date &&
                x.Status == CalendarDayStatus.Active &&
                (x.AppliesToAll ||
                 (x.StandardId == standardId && (!x.DivisionId.HasValue || x.DivisionId == divisionId)) ||
                 (x.DivisionId == divisionId && !x.StandardId.HasValue))))
            .OrderByDescending(x => x.DayType)
            .FirstOrDefault(x => x.DayType != DayType.WorkingDay);

        return CreateCalendarInsight(calendarDay);
    }

    private static LessonPlanInsight CreateLeaveInsight(EmployeeLeave approvedLeave)
    {
        return approvedLeave.HalfDay
            ? new LessonPlanInsight(
                "Leave",
                "warning",
                "Approved half-day leave exists for this date. Review the actual leave timing before creating this lesson plan.",
                false)
            : new LessonPlanInsight(
                "Leave",
                "error",
                "Approved leave exists for this date. Lesson plan creation is blocked for this slot.",
                true);
    }

    private static LessonPlanInsight CreateCalendarInsight(AcademicCalendarDay? calendarDay)
    {
        if (calendarDay == null)
        {
            return LessonPlanInsight.None;
        }

        var type = calendarDay.DayType.ToString();
        var blocksPlanCreation = CalendarDayBlockingRules.BlocksLessonPlan(calendarDay.DayType);
        var message = calendarDay.DayType switch
        {
            DayType.Holiday => $"Holiday: {calendarDay.Title}. Lesson plan creation is blocked for this date.",
            DayType.Vacation => $"Vacation: {calendarDay.Title}. Lesson plan creation is blocked for this date.",
            DayType.HalfDay => $"Half day: {calendarDay.Title}. Check whether this period falls inside working hours before planning.",
            DayType.EmergencyClosure => $"Emergency closure: {calendarDay.Title}. Lesson plan creation is blocked for this date.",
            _ => $"{type}: {calendarDay.Title}. Review this calendar insight before creating the lesson plan."
        };

        return new LessonPlanInsight(type, blocksPlanCreation ? "error" : "warning", message, blocksPlanCreation);
    }

    private static string BuildDefaultHomeworkDescription(LessonPlan lessonPlan)
    {
        var parts = new List<string>
        {
            $"Homework from approved lesson plan: {lessonPlan.Topic}."
        };

        if (!string.IsNullOrWhiteSpace(lessonPlan.LearningObjective))
        {
            parts.Add($"Learning objective: {lessonPlan.LearningObjective}");
        }

        if (!string.IsNullOrWhiteSpace(lessonPlan.ResourcesRequired))
        {
            parts.Add($"Reference resources: {lessonPlan.ResourcesRequired}");
        }

        return string.Join(Environment.NewLine, parts);
    }

    private sealed record LessonPlanInsight(
        string? Type,
        string? Severity,
        string? Message,
        bool BlocksPlanCreation)
    {
        public static LessonPlanInsight None { get; } = new(null, null, null, false);
    }
}
