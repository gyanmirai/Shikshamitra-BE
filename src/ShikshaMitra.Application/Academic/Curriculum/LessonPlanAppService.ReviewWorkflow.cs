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
    [Authorize(ShikshaMitraSubmodulePermissions.Academics.CurriculumManagement_LessonPlan.Add)]
    [UnitOfWork(true)]
    public async Task<LessonPlanDto> CreateAsync(CreateLessonPlanDto input)
    {
        await EnsureOwnTeacherRecordAsync(input.TeacherId, input.StandardId, input.DivisionId, input.AcademicYearId, "create");
        await EnsureChapterMatchesPlanTargetAsync(input.ChapterId, input.StandardId, input.SubjectId);

        // PlannedDate is a school-calendar date selected in the browser. Preserve the
        // submitted offset for calendar validation, then persist its UTC instant.
        // Converting to DateTime before taking Date shifts positive-offset midnights
        // into the previous UTC date (for example, 15 Sep IST becomes 14 Sep UTC).
        var plannedLocalDate = input.PlannedDate.Date;
        var plannedDateUtc = input.PlannedDate.UtcDateTime;
        await EnsureLessonPlanCanBeCreatedForLocalDateAsync(input.TeacherId, plannedLocalDate, input.StandardId, input.DivisionId);
        await EnsureUniqueLessonPlanAsync(input.TeacherId, plannedDateUtc, input.Topic, input.TimetableSlotId);

        var lessonPlan = new LessonPlan(
            GuidGenerator.Create(),
            CurrentTenant.Id,
            input.AcademicYearId,
            input.TeacherId,
            input.StandardId,
            input.DivisionId,
            input.SubjectId,
            input.ChapterId,
            plannedDateUtc,
            input.Topic,
            input.PlannedCompletionPercentage,
            input.TimetableSlotId,
            input.IsAiGenerated
        );

        await teacherReassignmentManager.EnsureCurrentTimetableTeacherAsync(lessonPlan);

        lessonPlan.UpdatePlan(
            input.ChapterId,
            input.Topic,
            input.LearningObjective,
            input.TeachingMethod,
            input.ResourcesRequired,
            input.PlannedCompletionPercentage
        );

        if (input.Status == LessonPlanStatus.Submitted)
        {
            lessonPlan.Submit();
        }

        await EnsureLessonPlanAccessAsync(lessonPlan, "lesson-plan-create");
        await lessonPlanProgressManager.EnsureTargetAsync(lessonPlan, input.ChapterId, input.PlannedCompletionPercentage);
        var notices = lessonPlan.Status == LessonPlanStatus.Submitted && CurrentTenant.Id is Guid school
            ? LessonPlanSubmissionNotification.Record(school, [lessonPlan]) : [];
        var inserted = await lessonPlanRepository.InsertAsync(lessonPlan, autoSave: true);
        await CaptureLessonPlanNoticesAsync(notices);
        return (await MapLessonPlansAsync(new[] { inserted })).Single();
    }

    [Authorize(ShikshaMitraSubmodulePermissions.Academics.CurriculumManagement_LessonPlan.Add)]
    public async Task<LessonPlanDto> UpdateAsync(Guid id, UpdateLessonPlanDto input)
    {
        var lessonPlan = await lessonPlanRepository.GetAsync(id);
        await EnsureLessonPlanAccessAsync(lessonPlan, "lesson-plan-update");
        await EnsureCurrentTeacherOwnsLessonPlanAsync(lessonPlan, "revise");
        EnsureLessonPlanEditable(lessonPlan);
        await EnsureChapterMatchesPlanTargetAsync(input.ChapterId, lessonPlan.StandardId, lessonPlan.SubjectId);
        await lessonPlanProgressManager.EnsureTargetAsync(lessonPlan, input.ChapterId, input.PlannedCompletionPercentage);

        await EnsureUniqueLessonPlanAsync(
            lessonPlan.TeacherId,
            lessonPlan.PlannedDate,
            input.Topic,
            lessonPlan.TimetableSlotId,
            lessonPlan.Id
        );

        lessonPlan.UpdatePlan(
            input.ChapterId,
            input.Topic,
            input.LearningObjective,
            input.TeachingMethod,
            input.ResourcesRequired,
            input.PlannedCompletionPercentage
        );

        await lessonPlanRepository.UpdateAsync(lessonPlan);
        return await GetAsync(id);
    }

    [Authorize(ShikshaMitraSubmodulePermissions.Academics.CurriculumManagement_LessonPlan.Add)]
    [UnitOfWork(true)]
    public async Task<LessonPlanDto> SubmitAsync(Guid id)
    {
        var lessonPlan = await lessonPlanRepository.GetAsync(id);
        await EnsureLessonPlanAccessAsync(lessonPlan, "lesson-plan-submit");
        await EnsureCurrentTeacherOwnsLessonPlanAsync(lessonPlan, "submit");
        EnsureLessonPlanSubmittable(lessonPlan);
        await EnsureChapterMatchesPlanTargetAsync(lessonPlan.ChapterId, lessonPlan.StandardId, lessonPlan.SubjectId);
        await EnsureLessonPlanCanBeCreatedForLocalDateAsync(
            lessonPlan.TeacherId,
            LessonPlanCalendarDate.FromStoredInstant(lessonPlan.PlannedDate),
            lessonPlan.StandardId,
            lessonPlan.DivisionId);
        await EnsureUniqueLessonPlanAsync(lessonPlan.TeacherId, lessonPlan.PlannedDate, lessonPlan.Topic, lessonPlan.TimetableSlotId, lessonPlan.Id);
        await lessonPlanProgressManager.EnsureTargetAsync(lessonPlan, lessonPlan.ChapterId, lessonPlan.PlannedCompletionPercentage);

        lessonPlan.Submit();
        var notices = CurrentTenant.Id is Guid school ? LessonPlanSubmissionNotification.Record(school, [lessonPlan]) : [];
        await lessonPlanRepository.UpdateAsync(lessonPlan, autoSave: notices.Count != 0);
        await CaptureLessonPlanNoticesAsync(notices);
        return await GetAsync(id);
    }

    [Authorize(ShikshaMitraSubmodulePermissions.Academics.CurriculumManagement_LessonPlan.Add)]
    [UnitOfWork(true)]
    public async Task BulkSubmitAsync(BulkSubmitLessonPlansDto input)
    {
        var submitted = new List<LessonPlan>(input.LessonPlanIds.Count);
        foreach (var id in input.LessonPlanIds)
        {
            var plan = await lessonPlanRepository.GetAsync(id);
            await EnsureLessonPlanAccessAsync(plan, "lesson-plan-submit");
            await EnsureCurrentTeacherOwnsLessonPlanAsync(plan, "submit");
            EnsureLessonPlanSubmittable(plan);
            await EnsureChapterMatchesPlanTargetAsync(plan.ChapterId, plan.StandardId, plan.SubjectId);
            await EnsureLessonPlanCanBeCreatedForLocalDateAsync(
                plan.TeacherId,
                LessonPlanCalendarDate.FromStoredInstant(plan.PlannedDate),
                plan.StandardId,
                plan.DivisionId);
            await EnsureUniqueLessonPlanAsync(plan.TeacherId, plan.PlannedDate, plan.Topic, plan.TimetableSlotId, plan.Id);
            await lessonPlanProgressManager.EnsureTargetAsync(plan, plan.ChapterId, plan.PlannedCompletionPercentage);
            plan.Submit();
            await lessonPlanRepository.UpdateAsync(plan);
            submitted.Add(plan);
        }

        if (CurrentTenant.Id is not Guid school || submitted.Count == 0) return;
        var notices = LessonPlanSubmissionNotification.Record(school, submitted);
        if (notices.Count == 0) return;
        await CurrentUnitOfWork!.SaveChangesAsync();
        await CaptureLessonPlanNoticesAsync(notices);
    }

    [Authorize(ShikshaMitraSubmodulePermissions.Academics.CurriculumManagement_LessonPlan.Add)]
    [UnitOfWork(true)]
    public async Task<LessonPlanDto> ApproveAsync(Guid id, ReviewRemarksDto input)
    {
        await EnsureCanReviewLessonPlansAsync();
        var lessonPlan = await lessonPlanRepository.GetAsync(id);
        await EnsureLessonPlanAccessAsync(lessonPlan, "lesson-plan-approve");
        await EnsureReviewerIsNotPlanOwnerAsync(lessonPlan);

        if (!await IsClassTeacherForPlanAsync(lessonPlan) && !await IsReportingManagerOrAdminAsync(lessonPlan.TeacherId))
        {
            throw new AbpAuthorizationException("You can only review lesson plans of employees in your reporting hierarchy.");
        }

        if (lessonPlan.Status == LessonPlanStatus.Approved)
        {
            return await GetAsync(id);
        }

        EnsurePlanIsAwaitingReview(lessonPlan);

        lessonPlan.Approve(CurrentUser.GetId(), input.Comment);
        await SaveReviewAsync(lessonPlan);
        return await GetAsync(id);
    }

    [Authorize(ShikshaMitraSubmodulePermissions.Academics.CurriculumManagement_LessonPlan.Add)]
    [UnitOfWork(true)]
    public async Task<LessonPlanDto> RejectAsync(Guid id, ReviewRemarksDto input)
    {
        await EnsureCanReviewLessonPlansAsync();
        EnsureReviewCommentPresent(input, "reject");
        var lessonPlan = await lessonPlanRepository.GetAsync(id);
        await EnsureLessonPlanAccessAsync(lessonPlan, "lesson-plan-reject");
        await EnsureReviewerIsNotPlanOwnerAsync(lessonPlan);

        if (!await IsClassTeacherForPlanAsync(lessonPlan) && !await IsReportingManagerOrAdminAsync(lessonPlan.TeacherId))
        {
            throw new AbpAuthorizationException("You can only review lesson plans of employees in your reporting hierarchy.");
        }

        if (lessonPlan.Status == LessonPlanStatus.Rejected)
        {
            return await GetAsync(id);
        }

        EnsurePlanIsAwaitingReview(lessonPlan);

        lessonPlan.Reject(CurrentUser.GetId(), input.Comment);
        await SaveReviewAsync(lessonPlan);
        return await GetAsync(id);
    }

    [Authorize(ShikshaMitraSubmodulePermissions.Academics.CurriculumManagement_LessonPlan.Add)]
    [UnitOfWork(true)]
    public async Task<LessonPlanDto> RequestChangesAsync(Guid id, ReviewRemarksDto input)
    {
        await EnsureCanReviewLessonPlansAsync();
        EnsureReviewCommentPresent(input, "request changes for");
        var lessonPlan = await lessonPlanRepository.GetAsync(id);
        await EnsureLessonPlanAccessAsync(lessonPlan, "lesson-plan-request-changes");
        await EnsureReviewerIsNotPlanOwnerAsync(lessonPlan);

        if (!await IsClassTeacherForPlanAsync(lessonPlan) && !await IsReportingManagerOrAdminAsync(lessonPlan.TeacherId))
        {
            throw new AbpAuthorizationException("You can only review lesson plans of employees in your reporting hierarchy.");
        }

        if (lessonPlan.Status == LessonPlanStatus.NeedsChanges)
        {
            return await GetAsync(id);
        }

        EnsurePlanIsAwaitingReview(lessonPlan);

        lessonPlan.RequestChanges(CurrentUser.GetId(), input.Comment);
        await SaveReviewAsync(lessonPlan);
        return await GetAsync(id);
    }

    private async Task SaveReviewAsync(LessonPlan plan)
    {
        var notice = CurrentTenant.Id is Guid school && plan.TenantId == school
            ? LessonPlanNotificationSource.Record(plan, CurrentUser.GetId()) : null;
        await lessonPlanRepository.UpdateAsync(plan, autoSave: notice != null);
        if (notice != null) await CaptureLessonPlanNoticesAsync([notice]);
    }

    private Task CaptureLessonPlanNoticesAsync(IReadOnlyList<CurriculumNoticeCapture> notices) =>
        notices.Count == 0 ? Task.CompletedTask : LazyServiceProvider.LazyGetRequiredService<SubjectAllocationNotification>()
            .CaptureAsync(notices, CurrentUser.Id, LessonPlanNotificationSource.Type);

    [Authorize(ShikshaMitraSubmodulePermissions.Academics.CurriculumManagement_LessonPlan.Add)]
    public async Task<HomeworkCreateResponseDto> CreateHomeworkFromLessonPlanAsync(Guid id, CreateHomeworkFromLessonPlanDto input)
    {
        var lessonPlan = await lessonPlanRepository.GetAsync(id);
        await EnsureLessonPlanAccessAsync(lessonPlan, "lesson-plan-create-homework");
        await EnsureOwnTeacherRecordAsync(lessonPlan.TeacherId, lessonPlan, "create homework from");

        if (lessonPlan.Status != LessonPlanStatus.Approved)
        {
            throw new UserFriendlyException("Homework can be created only from an approved lesson plan.");
        }

        var title = string.IsNullOrWhiteSpace(input.Title)
            ? lessonPlan.Topic
            : input.Title.Trim();

        var description = string.IsNullOrWhiteSpace(input.Description)
            ? BuildDefaultHomeworkDescription(lessonPlan)
            : input.Description.Trim();

        var homework = new CreateHomeworkDto
        {
            StandardId = lessonPlan.StandardId,
            SubjectId = lessonPlan.SubjectId,
            ChapterId = lessonPlan.ChapterId,
            ChapterIds = new List<Guid> { lessonPlan.ChapterId },
            Title = title,
            Description = description,
            HomeworkTypeId = input.HomeworkTypeId,
            SubmissionType = input.SubmissionType,
            DivisionSchedules = new List<CreateHomeworkDivisionScheduleDto>
            {
                new()
                {
                    DivisionId = lessonPlan.DivisionId,
                    PublishAt = input.PublishAt,
                    DueAt = input.DueAt
                }
            }
        };

        return await homeworkAppService.CreateAsync(input.AcademicMediumId, homework, attachmentBlobName: null);
    }
}
