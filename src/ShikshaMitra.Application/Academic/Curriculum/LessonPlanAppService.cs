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

[Authorize]
public partial class LessonPlanAppService(
    IRepository<LessonPlan, Guid> lessonPlanRepository,
    IRepository<TeacherDiary, Guid> teacherDiaryRepository,
    LessonPlanProgressManager lessonPlanProgressManager,
    SubjectTeacherReassignmentManager teacherReassignmentManager,
    ITimetableRepository timetableRepository,
    IRepository<TimetableSlot, Guid> timetableSlotRepository,
    IRepository<Standard, Guid> standardRepository,
    IRepository<Division, Guid> divisionRepository,
    IRepository<Subject, Guid> subjectRepository,
    IRepository<AssignedSubject, Guid> assignedSubjectRepository,
    IRepository<AssignedSubjectChapter, Guid> chapterRepository,
    IRepository<TeacherSubjectAllocation, Guid> teacherSubjectAllocationRepository,
    IRepository<Employee, Guid> employeeRepository,
    IRepository<ClassTeacherAssignment, Guid> classTeacherRepository,
    IRepository<IdentityUser, Guid> identityUserRepository,
    IRepository<AcademicCalendarDay, Guid> calendarDayRepository,
    IRepository<EmployeeLeave, Guid> employeeLeaveRepository,
    IRepository<EducationMediumStage, Guid> mediumStageRepository,
    IHomeworkAppService homeworkAppService,
    IUserScopeAccessService userScopeAccessService,
    IClassTeacherAccessService classTeacherAccessService,
    IReportingManagerAccessService reportingManagerAccessService
) : ApplicationService, ILessonPlanAppService
{
    private static readonly string[] LessonPlanReviewerRoles =
    {
        "admin",
        "administrator",
        "coordinator",
        "academic coordinator"
    };

    [Authorize(ShikshaMitraSubmodulePermissions.Academics.CurriculumManagement_LessonPlan.View)]
    public async Task<PagedResultDto<LessonPlanDto>> GetListAsync(GetLessonPlansInput input)
    {
        var query = await lessonPlanRepository.GetQueryableAsync();
        query = await ApplyLessonPlanFiltersAsync(query, input);
        var unscopedQuery = query;

        HashSet<Guid> accessibleTeacherIds = [];
        if (!IsAdminUser() && await HasClassTeacherAccessAsync())
        {
            query = await FilterClassTeacherPlansAsync(query);
        }
        else if (!IsAdminUser())
        {
            accessibleTeacherIds = await GetCurrentAccessibleTeacherIdsAsync();
            if (accessibleTeacherIds.Count == 0)
            {
                return new PagedResultDto<LessonPlanDto>(0, new List<LessonPlanDto>());
            }

            var scopedQuery = await userScopeAccessService.ApplyCurrentUserScopeAsync(query);
            var subjectOwnedPlanIds = await GetTeacherAndReporteeSubjectOwnedPlanIdsAsync(unscopedQuery, accessibleTeacherIds);

            query = scopedQuery
                .Concat(unscopedQuery.Where(plan => accessibleTeacherIds.Contains(plan.TeacherId)))
                .Concat(unscopedQuery.Where(plan => subjectOwnedPlanIds.Contains(plan.Id)))
                .Distinct();

            query = query.Where(plan => accessibleTeacherIds.Contains(plan.TeacherId));
        }

        var count = await AsyncExecuter.CountAsync(query);
        var list = await AsyncExecuter.ToListAsync(
            query
                .OrderByDescending(x => x.CreationTime)
                .Skip(input.SkipCount)
                .Take(input.MaxResultCount)
        );

        var items = await MapLessonPlansAsync(list);
        return new PagedResultDto<LessonPlanDto>(count, items);
    }

    [Authorize(ShikshaMitraSubmodulePermissions.Academics.CurriculumManagement_LessonPlan.View)]
    public async Task<LessonPlanTimelineDto> GetTimelineAsync(DateTimeOffset date, Guid? teacherId = null, Guid? academicMediumId = null)
    {
        var targetTeacherId = await ResolveTimelineTeacherIdAsync(teacherId);

        HashSet<Guid> accessibleTeacherIds = [];
        if (!IsAdminUser() && !await HasClassTeacherAccessAsync())
        {
            accessibleTeacherIds = await GetCurrentAccessibleTeacherIdsAsync();
            if (accessibleTeacherIds.Count == 0 || !accessibleTeacherIds.Contains(targetTeacherId))
            {
                throw new AbpAuthorizationException("You are not authorized to view this timeline.");
            }
        }
        // PlannedDate is persisted as an instant. A local midnight can fall on
        // the previous UTC date, so matching either date admits adjacent-day
        // plans. Use one non-overlapping interval for the requested local day.
        var selectedDate = date.Date;
        var dayStartUtc = new DateTimeOffset(selectedDate, date.Offset).UtcDateTime;
        var dayEndUtc = new DateTimeOffset(selectedDate.AddDays(1), date.Offset).UtcDateTime;
        var lessonPlansQuery = await lessonPlanRepository.GetQueryableAsync();
        lessonPlansQuery = lessonPlansQuery.Where(x => x.TeacherId == targetTeacherId &&
            x.PlannedDate >= dayStartUtc && x.PlannedDate < dayEndUtc);

        List<Guid>? allowedStandardIds = null;
        if (academicMediumId.HasValue)
        {
            var mediumStageQuery = await mediumStageRepository.GetQueryableAsync();
            var stageIds = await AsyncExecuter.ToListAsync(mediumStageQuery
                .Where(m => m.EducationMediumId == academicMediumId.Value)
                .Select(m => m.Id));

            var standardQuery = await standardRepository.GetQueryableAsync();
            allowedStandardIds = await AsyncExecuter.ToListAsync(standardQuery
                .Where(s => stageIds.Contains(s.EducationMediumStageId))
                .Select(s => s.Id));

            lessonPlansQuery = lessonPlansQuery.Where(lp => allowedStandardIds.Contains(lp.StandardId));
        }

        var unscopedLessonPlansQuery = lessonPlansQuery;
        if (!IsAdminUser() && await HasClassTeacherAccessAsync())
        {
            lessonPlansQuery = await FilterClassTeacherPlansAsync(lessonPlansQuery);
        }
        else if (!IsAdminUser())
        {
            var scopedLessonPlansQuery = await userScopeAccessService.ApplyCurrentUserScopeAsync(lessonPlansQuery);
            var subjectOwnedPlanIds = await GetTeacherAndReporteeSubjectOwnedPlanIdsAsync(unscopedLessonPlansQuery, accessibleTeacherIds);

            lessonPlansQuery = scopedLessonPlansQuery
                .Concat(unscopedLessonPlansQuery.Where(plan => accessibleTeacherIds.Contains(plan.TeacherId)))
                .Concat(unscopedLessonPlansQuery.Where(plan => subjectOwnedPlanIds.Contains(plan.Id)))
                .Distinct();
        }

        var lessonPlans = await AsyncExecuter.ToListAsync(lessonPlansQuery);

        // A rejected plan remains available in list/history views, but once its
        // timetable slot has a replacement it must not compete with the active
        // plan for the single daily-timeline card.
        var supersededRejectedPlanIds = lessonPlans
            .Where(plan =>
                plan.Status == LessonPlanStatus.Rejected &&
                plan.TimetableSlotId.HasValue &&
                lessonPlans.Any(replacement =>
                    replacement.Id != plan.Id &&
                    replacement.Status != LessonPlanStatus.Rejected &&
                    replacement.TimetableSlotId == plan.TimetableSlotId &&
                    replacement.StandardId == plan.StandardId &&
                    replacement.DivisionId == plan.DivisionId &&
                    replacement.SubjectId == plan.SubjectId))
            .Select(plan => plan.Id)
            .ToHashSet();
        lessonPlans = lessonPlans
            .Where(plan => !supersededRejectedPlanIds.Contains(plan.Id))
            .ToList();

        var mappedPlans = await MapLessonPlansAsync(lessonPlans);
        var mappedById = mappedPlans.ToDictionary(x => x.Id);
        var matchedPlanIds = new HashSet<Guid>();
        var slots = new List<TimelineSlotDto>();
        var timetableDay = ToTimetableDay(selectedDate.DayOfWeek);

        if (timetableDay != null)
        {
            // Project only this teacher's periods for the requested weekday. Starting
            // at the timetable root preserves ABP's tenant filter for child slots.
            var timetableQuery = await timetableRepository.GetQueryableAsync();
            if (!IsAdminUser() && await HasClassTeacherAccessAsync() &&
                !(await GetCurrentAccessibleTeacherIdsAsync()).Contains(targetTeacherId))
            {
                var assignments = await GetCurrentClassTeacherAssignmentsAsync();
                timetableQuery = timetableQuery.Where(timetable => assignments.Any(assignment =>
                    assignment.StandardId == timetable.StandardId && assignment.DivisionId == timetable.DivisionId));
            }
            var teachingSlotsQuery =
                from timetable in timetableQuery
                where timetable.Status == TimetableStatus.Published
                from slot in timetable.Slots
                where slot.Day == timetableDay.Value
                from slotSubject in slot.Subjects
                where slotSubject.TeacherId == targetTeacherId
                orderby timetable.Id, slot.Sequence, slot.Id, slotSubject.Id
                select new
                {
                    timetable.StandardId,
                    timetable.DivisionId,
                    TimetableSlotId = slot.Id,
                    slot.Sequence,
                    slot.StartTime,
                    slot.EndTime,
                    slotSubject.SubjectId
                };
            if (allowedStandardIds != null)
            {
                teachingSlotsQuery = teachingSlotsQuery.Where(x => allowedStandardIds.Contains(x.StandardId));
            }
            var teachingSlots = await AsyncExecuter.ToListAsync(teachingSlotsQuery);
            if (teachingSlots.Count > 0)
            {
                var standardIds = teachingSlots.Select(x => x.StandardId).Distinct().ToList();
                var divisionIds = teachingSlots.Select(x => x.DivisionId).Distinct().ToList();
                var subjectIds = teachingSlots.Select(x => x.SubjectId).Distinct().ToList();
                var standards = await AsyncExecuter.ToListAsync((await standardRepository.GetQueryableAsync())
                    .Where(x => standardIds.Contains(x.Id)).Select(x => new { x.Id, x.Name }));
                var divisions = await AsyncExecuter.ToListAsync((await divisionRepository.GetQueryableAsync())
                    .Where(x => divisionIds.Contains(x.Id)).Select(x => new { x.Id, x.Name }));
                var subjects = await AsyncExecuter.ToListAsync((await subjectRepository.GetQueryableAsync())
                    .Where(x => subjectIds.Contains(x.Id)).Select(x => new { x.Id, x.Name }));

                var selectedDateOnly = DateOnly.FromDateTime(selectedDate);
                var approvedLeave = (await employeeLeaveRepository.GetListAsync(x =>
                        x.EmployeeId == targetTeacherId &&
                        x.Status == EmployeeLeaveStatusType.Approved &&
                        x.StartDateOnly <= selectedDateOnly &&
                        x.EndDateOnly >= selectedDateOnly))
                    .OrderByDescending(x => x.HalfDay)
                    .FirstOrDefault();
                var calendarDays = approvedLeave == null
                    ? await calendarDayRepository.GetListAsync(day =>
                        day.Date >= selectedDate && day.Date < selectedDate.AddDays(1) &&
                        day.Status == CalendarDayStatus.Active &&
                        (day.AppliesToAll ||
                         (day.StandardId.HasValue && standardIds.Contains(day.StandardId.Value)) ||
                         (day.DivisionId.HasValue && divisionIds.Contains(day.DivisionId.Value))))
                    : [];
                var insightsByClass = new Dictionary<(Guid StandardId, Guid DivisionId), LessonPlanInsight>();

                foreach (var slot in teachingSlots)
                {
                    var standard = standards.FirstOrDefault(s => s.Id == slot.StandardId);
                    var division = divisions.FirstOrDefault(d => d.Id == slot.DivisionId);
                    var subject = subjects.FirstOrDefault(sub => sub.Id == slot.SubjectId);
                    var slotStartTime = slot.StartTime.ToString("hh:mm tt");
                    var slotEndTime = slot.EndTime.ToString("hh:mm tt");
                    var plan = lessonPlans.FirstOrDefault(lp =>
                        !matchedPlanIds.Contains(lp.Id) &&
                        lp.TimetableSlotId == slot.TimetableSlotId &&
                        MatchesTimelineContext(lp, targetTeacherId, slot.StandardId, slot.DivisionId, slot.SubjectId));

                    // A saved timetable can replace slot IDs. Recover a plan only
                    // when its date, teacher, class and subject match unambiguously.
                    if (plan == null)
                    {
                        var contextualPlans = lessonPlans
                            .Where(lp =>
                                !matchedPlanIds.Contains(lp.Id) &&
                                lp.StandardId == slot.StandardId &&
                                lp.DivisionId == slot.DivisionId &&
                                lp.SubjectId == slot.SubjectId &&
                                lp.TimetableSlotId != slot.TimetableSlotId)
                            .ToList();
                        var timeMatchedPlans = contextualPlans
                            .Where(lp =>
                                mappedById.TryGetValue(lp.Id, out var dto) &&
                                dto.StartTime == slotStartTime &&
                                dto.EndTime == slotEndTime)
                            .ToList();

                        if (timeMatchedPlans.Count == 1)
                        {
                            plan = timeMatchedPlans[0];
                        }
                        else if (contextualPlans.Count == 1)
                        {
                            plan = contextualPlans[0];
                        }
                    }

                    LessonPlanDto? mappedPlan = null;
                    if (plan != null && mappedById.TryGetValue(plan.Id, out var dto))
                    {
                        mappedPlan = dto;
                        matchedPlanIds.Add(dto.Id);
                    }

                    var classKey = (slot.StandardId, slot.DivisionId);
                    if (!insightsByClass.TryGetValue(classKey, out var insight))
                    {
                        var calendarDay = calendarDays
                            .Where(day => day.AppliesToAll ||
                                (day.StandardId == slot.StandardId &&
                                 (!day.DivisionId.HasValue || day.DivisionId == slot.DivisionId)) ||
                                (day.DivisionId == slot.DivisionId && !day.StandardId.HasValue))
                            .OrderByDescending(day => day.DayType)
                            .FirstOrDefault(day => day.DayType != DayType.WorkingDay);
                        insight = approvedLeave != null
                            ? CreateLeaveInsight(approvedLeave)
                            : CreateCalendarInsight(calendarDay);
                        insightsByClass[classKey] = insight;
                    }

                    slots.Add(new TimelineSlotDto
                    {
                        TimetableSlotId = slot.TimetableSlotId,
                        PeriodName = $"Period {slot.Sequence}",
                        StartTime = slotStartTime,
                        EndTime = slotEndTime,
                        StandardId = slot.StandardId,
                        StandardName = standard?.Name ?? "Class",
                        DivisionId = slot.DivisionId,
                        DivisionName = division?.Name ?? "Division",
                        SubjectId = slot.SubjectId,
                        SubjectName = subject?.Name ?? "Subject",
                        IsTimetableSlotOnly = plan == null,
                        LessonPlan = mappedPlan,
                        InsightType = insight.Type,
                        InsightSeverity = insight.Severity,
                        InsightMessage = insight.Message,
                        IsPlanCreationBlocked = insight.BlocksPlanCreation
                    });
                }
            }
        }

        foreach (var plan in mappedPlans.Where(plan => !matchedPlanIds.Contains(plan.Id)))
        {
            slots.Add(new TimelineSlotDto
            {
                TimetableSlotId = plan.TimetableSlotId ?? plan.Id,
                PeriodName = string.IsNullOrWhiteSpace(plan.PeriodName) ? "Manual Plan" : plan.PeriodName,
                StartTime = plan.StartTime ?? string.Empty,
                EndTime = plan.EndTime ?? string.Empty,
                StandardId = plan.StandardId,
                StandardName = plan.StandardName ?? "Class",
                DivisionId = plan.DivisionId,
                DivisionName = plan.DivisionName ?? "Division",
                SubjectId = plan.SubjectId,
                SubjectName = plan.SubjectName ?? "Subject",
                IsTimetableSlotOnly = false,
                LessonPlan = plan,
                InsightType = plan.InsightType,
                InsightSeverity = plan.InsightSeverity,
                InsightMessage = plan.InsightMessage,
                IsPlanCreationBlocked = plan.IsPlanCreationBlocked
            });
        }

        return new LessonPlanTimelineDto
        {
            Date = selectedDate,
            TeacherId = targetTeacherId,
            Slots = slots
                .OrderBy(s => string.IsNullOrWhiteSpace(s.StartTime))
                .ThenBy(s => s.StartTime)
                .ThenBy(s => s.PeriodName)
                .ToList()
        };
    }

    [Authorize(ShikshaMitraSubmodulePermissions.Academics.CurriculumManagement_LessonPlan.View)]
    public async Task<LessonPlanDto> GetAsync(Guid id)
    {
        var plan = await lessonPlanRepository.GetAsync(id);
        await EnsureLessonPlanAccessAsync(plan, "lesson-plan-read");

        if (!IsAdminUser() && !await IsClassTeacherForPlanAsync(plan))
        {
            var accessibleTeacherIds = await GetCurrentAccessibleTeacherIdsAsync();
            if (accessibleTeacherIds.Count == 0 || !accessibleTeacherIds.Contains(plan.TeacherId))
            {
                throw new AbpAuthorizationException("You are not authorized to view this lesson plan.");
            }
        }

        return (await MapLessonPlansAsync(new[] { plan })).Single();
    }

    private static bool MatchesTimelineContext(
        LessonPlan plan,
        Guid teacherId,
        Guid standardId,
        Guid divisionId,
        Guid subjectId) =>
        plan.TeacherId == teacherId &&
        plan.StandardId == standardId &&
        plan.DivisionId == divisionId &&
        plan.SubjectId == subjectId;

    [Authorize(ShikshaMitraSubmodulePermissions.Academics.CurriculumManagement_LessonPlan.View)]
    public async Task<LessonPlanChapterProgressDto> GetChapterProgressAsync(GetLessonPlanChapterProgressInput input)
    {
        await EnsureChapterMatchesPlanTargetAsync(input.ChapterId, input.StandardId, input.SubjectId);
        // Authorize the requested academic context without persisting a plan or
        // using an arbitrary teacher's ownership to bypass resource scope.
        var target = new LessonPlan(Guid.Empty, CurrentTenant.Id, input.AcademicYearId,
            Guid.Empty, input.StandardId, input.DivisionId, input.SubjectId, input.ChapterId,
            Clock.Now, string.Empty, 0);
        await EnsureLessonPlanAccessAsync(target, "lesson-plan-chapter-progress");
        return new LessonPlanChapterProgressDto
        {
            MinimumCompletionPercentage = await lessonPlanProgressManager.GetMinimumAsync(
                input.AcademicYearId, input.StandardId, input.DivisionId, input.SubjectId, input.ChapterId)
        };
    }
}
