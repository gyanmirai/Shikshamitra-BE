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
    private async Task<IQueryable<LessonPlan>> ApplyLessonPlanFiltersAsync(IQueryable<LessonPlan> query, GetLessonPlansInput input)
    {
        if (input.AcademicMediumId.HasValue)
        {
            var mediumStageQuery = await mediumStageRepository.GetQueryableAsync();
            var stageIds = await AsyncExecuter.ToListAsync(mediumStageQuery
                .Where(m => m.EducationMediumId == input.AcademicMediumId.Value)
                .Select(m => m.Id));

            var standardQuery = await standardRepository.GetQueryableAsync();
            var allowedStandardIds = await AsyncExecuter.ToListAsync(standardQuery
                .Where(s => stageIds.Contains(s.EducationMediumStageId))
                .Select(s => s.Id));

            query = query.Where(lp => allowedStandardIds.Contains(lp.StandardId));
        }

        if (input.AcademicYearId.HasValue) query = query.Where(x => x.AcademicYearId == input.AcademicYearId.Value);
        if (input.TeacherId.HasValue) query = query.Where(x => x.TeacherId == input.TeacherId.Value);
        if (input.StandardId.HasValue) query = query.Where(x => x.StandardId == input.StandardId.Value);
        if (input.DivisionId.HasValue) query = query.Where(x => x.DivisionId == input.DivisionId.Value);
        if (input.SubjectId.HasValue) query = query.Where(x => x.SubjectId == input.SubjectId.Value);
        if (input.ChapterId.HasValue) query = query.Where(x => x.ChapterId == input.ChapterId.Value);
        if (input.Status.HasValue) query = query.Where(x => x.Status == input.Status.Value);
        if (input.FromDate.HasValue) query = query.Where(x => x.PlannedDate.Date >= input.FromDate.Value.Date);
        if (input.ToDate.HasValue) query = query.Where(x => x.PlannedDate.Date <= input.ToDate.Value.Date);

        return query;
    }

    private async Task<List<LessonPlanDto>> MapLessonPlansAsync(IEnumerable<LessonPlan> lessonPlans)
    {
        var list = lessonPlans.ToList();
        var items = ObjectMapper.Map<List<LessonPlan>, List<LessonPlanDto>>(list);
        if (list.Count == 0)
        {
            return items;
        }

        var teacherIds = list.Select(x => x.TeacherId).Distinct().ToList();
        var standardIds = list.Select(x => x.StandardId).Distinct().ToList();
        var divisionIds = list.Select(x => x.DivisionId).Distinct().ToList();
        var subjectIds = list.Select(x => x.SubjectId).Distinct().ToList();
        var chapterIds = list.Select(x => x.ChapterId).Distinct().ToList();
        var lessonPlanIds = list.Select(x => x.Id).Distinct().ToList();
        var timetableSlotIds = list
            .Where(x => x.TimetableSlotId.HasValue)
            .Select(x => x.TimetableSlotId!.Value)
            .Distinct()
            .ToList();

        // Name lookups must not materialize the setup graph: its auto-includes traverse
        // the academic hierarchy and multiply rows even for a single class or subject.
        var teachers = await AsyncExecuter.ToListAsync((await employeeRepository.GetQueryableAsync())
            .Where(x => teacherIds.Contains(x.Id)).Select(x => new LessonEmployeeName(x.Id, x.UserId, x.FirstName, x.LastName)));
        var standards = await AsyncExecuter.ToListAsync((await standardRepository.GetQueryableAsync())
            .Where(x => standardIds.Contains(x.Id)).Select(x => new { x.Id, x.Name }));
        var divisions = await AsyncExecuter.ToListAsync((await divisionRepository.GetQueryableAsync())
            .Where(x => divisionIds.Contains(x.Id)).Select(x => new { x.Id, x.Name }));
        var subjects = await AsyncExecuter.ToListAsync((await subjectRepository.GetQueryableAsync())
            .Where(x => subjectIds.Contains(x.Id)).Select(x => new { x.Id, x.Name }));
        var chapters = await AsyncExecuter.ToListAsync((await chapterRepository.GetQueryableAsync())
            .Where(x => chapterIds.Contains(x.Id)).Select(x => new { x.Id, x.ChapterName }));
        var diaries = await AsyncExecuter.ToListAsync((await teacherDiaryRepository.GetQueryableAsync())
            .Where(x => lessonPlanIds.Contains(x.LessonPlanId))
            .Select(x => new { x.Id, x.LessonPlanId, x.Status, x.ActualCompletionPercentage }));
        var reviewerIds = list
            .Where(x => x.ReviewedBy.HasValue)
            .Select(x => x.ReviewedBy!.Value)
            .Distinct()
            .ToList();
        var reviewers = reviewerIds.Count > 0
            ? await AsyncExecuter.ToListAsync((await employeeRepository.GetQueryableAsync())
                .Where(x => x.UserId.HasValue && reviewerIds.Contains(x.UserId.Value))
                .Select(x => new LessonEmployeeName(x.Id, x.UserId, x.FirstName, x.LastName)))
            : new List<LessonEmployeeName>();
        var reviewerUsers = reviewerIds.Count > 0
            ? await AsyncExecuter.ToListAsync((await identityUserRepository.GetQueryableAsync())
                .Where(x => reviewerIds.Contains(x.Id))
                .Select(x => new LessonIdentityName(x.Id, x.Name, x.Surname, x.UserName)))
            : new List<LessonIdentityName>();
        var timetableSlots = new List<LessonSlotLookup>();

        if (timetableSlotIds.Count > 0)
        {
            timetableSlots = await AsyncExecuter.ToListAsync((await timetableSlotRepository.GetQueryableAsync())
                .Where(x => timetableSlotIds.Contains(x.Id))
                .Select(x => new LessonSlotLookup(x.Id, x.Sequence, x.StartTime, x.EndTime)));
        }

        var insights = await LoadLessonPlanInsightsAsync(list);
        foreach (var item in items)
        {
            var teacher = teachers.FirstOrDefault(x => x.Id == item.TeacherId);
            var standard = standards.FirstOrDefault(x => x.Id == item.StandardId);
            var division = divisions.FirstOrDefault(x => x.Id == item.DivisionId);
            var subject = subjects.FirstOrDefault(x => x.Id == item.SubjectId);
            var chapter = chapters.FirstOrDefault(x => x.Id == item.ChapterId);
            var reviewer = item.ReviewedBy.HasValue
                ? reviewers.FirstOrDefault(x => x.UserId == item.ReviewedBy.Value)
                : null;
            var reviewerUser = item.ReviewedBy.HasValue
                ? reviewerUsers.FirstOrDefault(x => x.Id == item.ReviewedBy.Value)
                : null;
            var diary = diaries.FirstOrDefault(x => x.LessonPlanId == item.Id);
            var timetableSlot = item.TimetableSlotId.HasValue
                ? timetableSlots.FirstOrDefault(x => x.Id == item.TimetableSlotId.Value)
                : null;

            item.TeacherName = teacher?.EmployeeName;
            item.StandardName = standard?.Name;
            item.DivisionName = division?.Name;
            item.SubjectName = subject?.Name;
            item.ChapterName = chapter?.ChapterName;
            item.ReviewedByName = reviewer?.EmployeeName ?? GetIdentityUserDisplayName(reviewerUser);
            item.PeriodName = timetableSlot != null ? $"Period {timetableSlot.Sequence}" : item.PeriodName;
            item.StartTime = timetableSlot?.StartTime.ToString("hh:mm tt");
            item.EndTime = timetableSlot?.EndTime.ToString("hh:mm tt");
            item.SlotStartTime = item.StartTime;
            item.SlotEndTime = item.EndTime;
            item.DiaryStatus = diary?.Status ?? default;
            item.ActualCompletionPercentage = diary?.ActualCompletionPercentage ?? 0;
            item.TeacherDiaryId = diary?.Id;

            var insight = insights[item.Id];
            item.InsightType = insight.Type;
            item.InsightSeverity = insight.Severity;
            item.InsightMessage = insight.Message;
            item.IsPlanCreationBlocked = insight.BlocksPlanCreation;
        }

        return items;
    }

    private sealed record LessonEmployeeName(Guid Id, Guid? UserId, string? FirstName, string? LastName)
    {
        public string EmployeeName => string.Join(" ", new[] { FirstName, LastName }.Where(part => !string.IsNullOrWhiteSpace(part)));
    }

    private sealed record LessonIdentityName(Guid Id, string? Name, string? Surname, string UserName);
    private sealed record LessonSlotLookup(Guid Id, int Sequence, TimeOnly StartTime, TimeOnly EndTime);

    private static string? GetIdentityUserDisplayName(LessonIdentityName? user)
    {
        if (user == null)
        {
            return null;
        }

        var fullName = string.Join(
            " ",
            new[] { user.Name, user.Surname }.Where(x => !string.IsNullOrWhiteSpace(x))
        );

        return string.IsNullOrWhiteSpace(fullName) ? user.UserName : fullName;
    }

    private async Task<List<TeacherDiaryDto>> MapTeacherDiariesAsync(IEnumerable<TeacherDiary> diaries)
    {
        var list = diaries.ToList();
        var items = ObjectMapper.Map<List<TeacherDiary>, List<TeacherDiaryDto>>(list);
        var teacherIds = list.Select(x => x.TeacherId).Distinct().ToList();
        var teachers = await AsyncExecuter.ToListAsync((await employeeRepository.GetQueryableAsync())
            .Where(x => teacherIds.Contains(x.Id)).Select(x => new LessonEmployeeName(x.Id, x.UserId, x.FirstName, x.LastName)));

        foreach (var item in items)
        {
            item.TeacherName = teachers.FirstOrDefault(x => x.Id == item.TeacherId)?.EmployeeName;
        }

        return items;
    }

    private static void ApplyDiaryInput(TeacherDiary diary, CreateUpdateTeacherDiaryDto input)
    {
        diary.Update(
            input.ActualDate.UtcDateTime,
            input.ClassConducted,
            input.ActualTopicCovered,
            input.ActualContentSummary,
            input.ActualCompletionPercentage,
            input.TeachingMethodUsed,
            input.StudentResponse,
            input.ClassUnderstandingLevel,
            input.StudentEngagementLevel,
            input.NeedRevision,
            input.Reflection,
            input.WhatWentWell,
            input.WhatWasDifficult,
            input.StudentsNeedingSupport,
            input.NextClassFollowUp,
            input.RemedialActionRequired,
            input.HomeworkAssigned,
            input.MissedReason,
            input.RescheduledToDate?.UtcDateTime,
            input.IsBackdated,
            input.BackdatedReason,
            input.TeacherRemarks
        );
    }
}
