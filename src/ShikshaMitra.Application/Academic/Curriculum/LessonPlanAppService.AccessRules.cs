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
    private async Task EnsureLessonPlanAccessAsync(LessonPlan lessonPlan, string operation)
    {
        var scope = await userScopeAccessService.GetCurrentUserScopeAsync();
        if (UserScopeQueryExtensions.HasAccessToEntity(lessonPlan, scope))
        {
            return;
        }

        if (IsAdminUser() || await IsClassTeacherForPlanAsync(lessonPlan))
        {
            return;
        }

        var accessibleTeacherIds = await GetCurrentAccessibleTeacherIdsAsync();
        if (accessibleTeacherIds.Contains(lessonPlan.TeacherId))
        {
            return;
        }

        var assignmentQuery = await assignedSubjectRepository.WithDetailsAsync(
            assignment => assignment.Teachers);
        var assignment = await AsyncExecuter.FirstOrDefaultAsync(
            assignmentQuery.Where(candidate =>
                candidate.StandardId == lessonPlan.StandardId &&
                candidate.SubjectId == lessonPlan.SubjectId));

        var assignedBySubject = assignment != null &&
            assignment.Teachers.Any(teacher => accessibleTeacherIds.Contains(teacher.TeacherId));

        var assignedByDivisionAllocation = await teacherSubjectAllocationRepository.AnyAsync(
            allocation =>
                allocation.StandardId == lessonPlan.StandardId &&
                allocation.DivisionId == lessonPlan.DivisionId &&
                allocation.SubjectId == lessonPlan.SubjectId &&
                allocation.Teachers.Any(teacher => accessibleTeacherIds.Contains(teacher.TeacherId)));

        if (!assignedBySubject && !assignedByDivisionAllocation)
        {
            userScopeAccessService.EnsureCanAccess(lessonPlan, scope, operation: operation);
        }
    }

    private Task<Employee?> GetCurrentEmployeeAsync()
    {
        if (!CurrentUser.Id.HasValue)
        {
            return Task.FromResult<Employee?>(null);
        }

        return employeeRepository.FirstOrDefaultAsync(x => x.UserId == CurrentUser.Id.Value);
    }

    private async Task<HashSet<Guid>> GetCurrentAccessibleTeacherIdsAsync()
    {
        var teacherIds = new HashSet<Guid>();
        if (!CurrentUser.Id.HasValue)
        {
            return teacherIds;
        }

        var currentUserId = CurrentUser.Id.Value;
        var currentEmployee = await employeeRepository.FirstOrDefaultAsync(x => x.UserId == currentUserId);
        if (currentEmployee != null)
        {
            teacherIds.Add(currentEmployee.Id);
        }

        var reporteeEmployeeIds = await reportingManagerAccessService.GetReporteeEmployeeIdsAsync(currentUserId);
        foreach (var reporteeId in reporteeEmployeeIds)
        {
            teacherIds.Add(reporteeId);
        }

        return teacherIds;
    }

    private async Task<HashSet<Guid>> GetTeacherAndReporteeSubjectOwnedPlanIdsAsync(
        IQueryable<LessonPlan> unscopedQuery,
        HashSet<Guid> accessibleTeacherIds)
    {
        if (IsAdminUser() || accessibleTeacherIds.Count == 0)
        {
            return new HashSet<Guid>();
        }

        var assignedSubjectQuery = await assignedSubjectRepository.WithDetailsAsync(
            assignment => assignment.Teachers);
        var assignedSubjects = await AsyncExecuter.ToListAsync(
            assignedSubjectQuery.Where(assignment =>
                assignment.Teachers.Any(teacher => accessibleTeacherIds.Contains(teacher.TeacherId))));
        var assignedSubjectKeys = assignedSubjects
            .Select(assignment => (assignment.StandardId, assignment.SubjectId))
            .ToHashSet();

        var allocations = await teacherSubjectAllocationRepository.GetListAsync(
            allocation => allocation.Teachers.Any(teacher => accessibleTeacherIds.Contains(teacher.TeacherId)));
        var allocatedSubjectKeys = allocations
            .Select(allocation => (allocation.StandardId, allocation.DivisionId, allocation.SubjectId))
            .ToHashSet();

        var teacherPlans = await AsyncExecuter.ToListAsync(
            unscopedQuery.Where(plan => accessibleTeacherIds.Contains(plan.TeacherId)));

        return teacherPlans
            .Where(plan =>
                assignedSubjectKeys.Contains((plan.StandardId, plan.SubjectId)) ||
                allocatedSubjectKeys.Contains((plan.StandardId, plan.DivisionId, plan.SubjectId)))
            .Select(plan => plan.Id)
            .ToHashSet();
    }

    private Task EnsureOwnTeacherRecordAsync(Guid teacherId, LessonPlan plan, string action) =>
        EnsureOwnTeacherRecordAsync(teacherId, plan.StandardId, plan.DivisionId, plan.AcademicYearId, action);

    private async Task EnsureOwnTeacherRecordAsync(Guid teacherId, Guid standardId, Guid divisionId,
        Guid? academicYearId, string action)
    {
        if (IsAdminUser() || await IsClassTeacherForTargetAsync(standardId, divisionId, academicYearId))
        {
            return;
        }

        var accessibleTeacherIds = await GetCurrentAccessibleTeacherIdsAsync();
        if (accessibleTeacherIds.Contains(teacherId))
        {
            return;
        }

        var currentEmployee = await GetCurrentEmployeeAsync();
        if (currentEmployee == null)
        {
            throw new AbpAuthorizationException(
                "Your authenticated user is not linked to an employee record, so lesson records cannot be created or changed.");
        }

        throw new AbpAuthorizationException($"You can only {action} your own lesson records.");
    }

    private async Task EnsureCurrentTeacherOwnsLessonPlanAsync(LessonPlan lessonPlan, string action)
    {
        var currentUserId = CurrentUser.GetId();
        if (lessonPlan.TeacherId == currentUserId)
        {
            return;
        }

        var assignedTeacher = await employeeRepository.FirstOrDefaultAsync(
            employee => employee.Id == lessonPlan.TeacherId && employee.UserId == currentUserId
        );
        if (assignedTeacher != null)
        {
            return;
        }

        throw new AbpAuthorizationException(
            $"Only the assigned teacher can {action} this lesson plan."
        );
    }

    private bool IsAdminUser()
    {
        return CurrentUser.Roles.Any(role =>
            string.Equals(role, "admin", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(role, "administrator", StringComparison.OrdinalIgnoreCase)) ||
            CurrentUser.IsInRole("admin") ||
            CurrentUser.IsInRole("administrator");
    }

	private Task<bool> HasClassTeacherAccessAsync() =>
		CurrentUser.Id.HasValue
			? classTeacherAccessService.HasAssignmentAsync(CurrentUser.Id.Value)
			: Task.FromResult(false);

    private async Task<IQueryable<ClassTeacherAssignment>> GetCurrentClassTeacherAssignmentsAsync()
    {
        var tenantId = CurrentTenant.Id;
        var userId = CurrentUser.Id;
        var identity = userId.HasValue ? await identityUserRepository.FindAsync(userId.Value) : null;
        if (identity is not { IsActive: true } || identity.TenantId != tenantId)
            return (await classTeacherRepository.GetQueryableAsync()).Where(_ => false);

        var employeeIds = (await employeeRepository.GetQueryableAsync())
            .Where(employee => employee.UserId == userId && employee.TenantId == tenantId)
            .Select(employee => employee.Id);
        return (await classTeacherRepository.GetQueryableAsync()).Where(assignment =>
            tenantId.HasValue && assignment.TenantId == tenantId &&
            assignment.Status == ClassTeacherAssignmentStatus.Active && employeeIds.Contains(assignment.TeacherId));
    }

    private Task<bool> IsClassTeacherForPlanAsync(LessonPlan plan) =>
        IsClassTeacherForTargetAsync(plan.StandardId, plan.DivisionId, plan.AcademicYearId);

    private async Task<bool> IsClassTeacherForTargetAsync(Guid standardId, Guid divisionId, Guid? academicYearId)
    {
        if (!await HasClassTeacherAccessAsync())
            return false;

        var assignments = await GetCurrentClassTeacherAssignmentsAsync();
        return await AsyncExecuter.AnyAsync(assignments.Where(assignment =>
            assignment.StandardId == standardId && assignment.DivisionId == divisionId &&
            (!assignment.AcademicYearId.HasValue || assignment.AcademicYearId == academicYearId)));
    }

    private async Task<IQueryable<LessonPlan>> FilterClassTeacherPlansAsync(IQueryable<LessonPlan> plans)
    {
        var assignments = await GetCurrentClassTeacherAssignmentsAsync();
        var accessibleTeacherIds = (await GetCurrentAccessibleTeacherIdsAsync()).ToArray();
        return plans.Where(plan => Enumerable.Contains(accessibleTeacherIds, plan.TeacherId) ||
            assignments.Any(assignment => assignment.StandardId == plan.StandardId &&
                assignment.DivisionId == plan.DivisionId &&
                (!assignment.AcademicYearId.HasValue || assignment.AcademicYearId == plan.AcademicYearId)));
    }

    private async Task<bool> IsReportingManagerOrAdminAsync(Guid planTeacherId)
    {
        if (IsAdminUser())
        {
            return true;
        }

        if (!CurrentUser.Id.HasValue)
        {
            return false;
        }

        var accessibleTeacherIds = await GetCurrentAccessibleTeacherIdsAsync();
        return accessibleTeacherIds.Contains(planTeacherId);
    }

    private async Task EnsureCanReviewLessonPlansAsync()
    {
        if (IsAdminUser())
        {
            return;
        }

        var hasReviewerRole = LessonPlanReviewerRoles.Any(role =>
            CurrentUser.Roles.Any(currentRole =>
                string.Equals(currentRole, role, StringComparison.OrdinalIgnoreCase) ||
                currentRole.Contains("coordinator", StringComparison.OrdinalIgnoreCase)) ||
            CurrentUser.IsInRole(role) ||
            (CurrentUser.Roles.Any(r => r.Contains("coordinator", StringComparison.OrdinalIgnoreCase))));

        if (hasReviewerRole)
        {
            return;
        }

        if (CurrentUser.Id.HasValue && await reportingManagerAccessService.HasReporteesAsync(CurrentUser.Id.Value))
        {
            return;
        }

        throw new AbpAuthorizationException(
            "Only Admin, Coordinator roles, or assigned Reporting Managers can approve, reject, or request changes for lesson plans.");
    }

    internal async Task<bool> CanReviewNotificationAsync(LessonPlan plan)
    {
        try
        {
            await EnsureCanReviewLessonPlansAsync();
            await EnsureLessonPlanAccessAsync(plan, "lesson-plan-review-notification");
            await EnsureReviewerIsNotPlanOwnerAsync(plan);
            return await IsClassTeacherForPlanAsync(plan) || await IsReportingManagerOrAdminAsync(plan.TeacherId);
        }
        catch (AbpAuthorizationException) { return false; }
        catch (BusinessException error) when (error.Code == UserScopeErrorCodes.AccessDenied) { return false; }
    }

    private async Task EnsureReviewerIsNotPlanOwnerAsync(LessonPlan lessonPlan)
    {
        var currentUserId = CurrentUser.GetId();
        if (lessonPlan.TeacherId == currentUserId)
        {
            throw new AbpAuthorizationException("You cannot review your own lesson plan.");
        }

        var teacher = await employeeRepository.FirstOrDefaultAsync(x => x.Id == lessonPlan.TeacherId);
        if (teacher?.UserId == currentUserId)
        {
            throw new AbpAuthorizationException("You cannot review your own lesson plan.");
        }
    }

    private static void EnsurePlanIsAwaitingReview(LessonPlan lessonPlan)
    {
        if (lessonPlan.Status != LessonPlanStatus.Submitted)
        {
            throw new UserFriendlyException("Only submitted lesson plans can be approved, rejected, or sent back for changes.");
        }
    }

    private static void EnsureLessonPlanEditable(LessonPlan lessonPlan)
    {
        if (lessonPlan.Status is LessonPlanStatus.Approved or LessonPlanStatus.Rejected)
        {
            throw new LessonPlanNotEditableException(lessonPlan.Status);
        }

        if (lessonPlan.Status is not (LessonPlanStatus.Draft or LessonPlanStatus.NeedsChanges))
        {
            throw new UserFriendlyException("Lesson plans can be edited only while draft or changes requested.");
        }
    }

    private static void EnsureLessonPlanSubmittable(LessonPlan lessonPlan)
    {
        if (lessonPlan.Status is LessonPlanStatus.Approved or LessonPlanStatus.Rejected)
        {
            throw new LessonPlanNotEditableException(lessonPlan.Status);
        }

        if (lessonPlan.Status == LessonPlanStatus.NeedsChanges)
        {
            throw new LessonPlanRevisionRequiredException();
        }

        if (lessonPlan.Status != LessonPlanStatus.Draft)
        {
            throw new UserFriendlyException("Only draft lesson plans can be submitted.");
        }
    }

    private static void EnsureReviewCommentPresent(ReviewRemarksDto input, string action)
    {
        if (string.IsNullOrWhiteSpace(input.Comment))
        {
            throw new UserFriendlyException($"Please add a reason to {action} this lesson plan.");
        }
    }
}
