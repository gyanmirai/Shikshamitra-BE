using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Academic.Calendar;
using ShikshaMitra.Academic.Curriculum;
using ShikshaMitra.Academic.Curriculum.Settings;
using ShikshaMitra.Academic.Notifications;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.TenantSettings.AcademicSetups;
using ShikshaMitra.TenantSettings.AcademicSetups.Divisions;
using ShikshaMitra.TenantSettings.Standards;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.Linq;
using Volo.Abp.Uow;

namespace ShikshaMitra.Academic.HomeworkAssignment;

public partial class HomeworkAppService
{
    internal async Task<IQueryable<HomeworkAssignmentEntity>> ApplyCurrentUserScopeAsync(
        IQueryable<HomeworkAssignmentEntity> query)
    {
        var scope = await userScopeAccessService.GetCurrentUserScopeAsync();
        if (scope.IsAdmin || scope.HasTenantWideScope())
        {
            return query;
        }

        var scopeFilteredQuery = userScopeAccessService.ApplyScope(query, scope);
        var teacherOwnedQuery = await GetCurrentTeacherSubjectOwnedHomeworkQueryAsync(query);
        var accessibleHomeworkIds = scopeFilteredQuery.Select(homework => homework.Id)
            .Union(teacherOwnedQuery.Select(homework => homework.Id));
        if (scope.DivisionIds.Count == 0)
        {
            // Explicit subject ownership remains valid without a separate generic
            // division scope. This is the normal case for subject teachers/HODs.
            return query.Where(homework => accessibleHomeworkIds.Contains(homework.Id));
        }

        // Homework can target multiple divisions while the legacy aggregate has no single
        // DivisionId. An exact division-scoped user may only see a homework when every
        // target division is inside their assigned scope.
        var divisionScopedQuery = query.Where(homework =>
            homework.DivisionSchedules.Any() &&
            homework.DivisionSchedules.All(schedule => scope.DivisionIds.Contains(schedule.DivisionId)));
        accessibleHomeworkIds = accessibleHomeworkIds.Union(divisionScopedQuery.Select(homework => homework.Id));

        return query.Where(homework => accessibleHomeworkIds.Contains(homework.Id));
    }

    internal async Task EnsureCurrentUserCanEvaluateDivisionAsync(HomeworkAssignmentEntity homework, Guid divisionId)
    {
        if (!CurrentUser.Id.HasValue ||
            (homework.DivisionId != divisionId && !homework.DivisionSchedules.Any(schedule => schedule.DivisionId == divisionId)))
            throw new BusinessException(HomeworkAssignmentErrorCodes.AccessDenied);

        var scope = await userScopeAccessService.GetCurrentUserScopeAsync();
        if (scope.HasTenantWideScope() || scope.DivisionIds.Contains(divisionId) ||
            scope.WildcardDivisionStandardIds.Contains(homework.StandardId))
            return;

        var allowedDivisions = await hierarchyScope.DivisionsAsync(await divisionRepository.GetQueryableAsync());
        if (await asyncExecuter.AnyAsync(allowedDivisions.Where(division =>
                division.Id == divisionId && division.StandardId == homework.StandardId)) ||
            await HasTeacherSubjectAccessAsync(homework.StandardId, homework.SubjectId, [divisionId]))
            return;

        throw new BusinessException(HomeworkAssignmentErrorCodes.AccessDenied);
    }

    internal async Task<List<Guid>> GetEvaluatableDivisionIdsAsync(HomeworkAssignmentEntity homework)
    {
        if (!CurrentUser.Id.HasValue)
            throw new BusinessException(HomeworkAssignmentErrorCodes.AccessDenied);

        var targets = homework.DivisionSchedules.Select(schedule => schedule.DivisionId).ToHashSet();
        if (homework.DivisionId.HasValue) targets.Add(homework.DivisionId.Value);
        var scope = await userScopeAccessService.GetCurrentUserScopeAsync();
        if (scope.HasTenantWideScope() || scope.WildcardDivisionStandardIds.Contains(homework.StandardId))
            return targets.ToList();

        var allowed = targets.Where(scope.DivisionIds.Contains).ToHashSet();
        var divisions = await hierarchyScope.DivisionsAsync(await divisionRepository.GetQueryableAsync());
        allowed.UnionWith(await asyncExecuter.ToListAsync(divisions.Where(division =>
            targets.Contains(division.Id) && division.StandardId == homework.StandardId).Select(division => division.Id)));

        var teacherIds = await GetCurrentAccessibleTeacherIdsAsync();
        if (teacherIds.Count == 0 || allowed.Count == targets.Count) return allowed.ToList();

        var subjects = await assignedSubjectRepository.WithDetailsAsync(assignment => assignment.Teachers);
        if (await asyncExecuter.AnyAsync(subjects.Where(assignment => assignment.StandardId == homework.StandardId &&
            assignment.SubjectId == homework.SubjectId && assignment.Teachers.Any(teacher => teacherIds.Contains(teacher.TeacherId)))))
            return targets.ToList();

        var allocations = await teacherSubjectAllocationRepository.GetQueryableAsync();
        allowed.UnionWith(await asyncExecuter.ToListAsync(allocations.Where(allocation =>
            allocation.StandardId == homework.StandardId && allocation.SubjectId == homework.SubjectId &&
            targets.Contains(allocation.DivisionId) && allocation.Teachers.Any(teacher => teacherIds.Contains(teacher.TeacherId)))
            .Select(allocation => allocation.DivisionId)));
        return allowed.ToList();
    }

    private async Task EnsureCurrentUserCanAccessHomeworkAsync(
        HomeworkAssignmentEntity homework,
        string operation)
    {
        var scope = await userScopeAccessService.GetCurrentUserScopeAsync();
        if (scope.IsAdmin || scope.HasTenantWideScope() ||
            (homework.DivisionSchedules.Count > 0 &&
             homework.DivisionSchedules.All(schedule => scope.DivisionIds.Contains(schedule.DivisionId))))
        {
            return;
        }

        if (await HasTeacherSubjectAccessAsync(
                homework.StandardId,
                homework.SubjectId,
                homework.DivisionSchedules.Select(schedule => schedule.DivisionId).Distinct().ToList()))
        {
            return;
        }

        userScopeAccessService.EnsureCanAccess(homework, scope, operation: operation);
    }

    private async Task EnsureCurrentUserCanAccessTargetAsync(
        Guid academicMediumId,
        Guid standardId,
        Guid subjectId,
        IEnumerable<Guid> divisionIds)
    {
        if (IsAdminUser())
        {
            return;
        }

        var scope = await userScopeAccessService.GetCurrentUserScopeAsync();
        var targetDivisionIds = divisionIds.Distinct().ToList();
        if (scope.IsAdmin || scope.HasTenantWideScope() ||
            (targetDivisionIds.Count > 0 && targetDivisionIds.All(scope.DivisionIds.Contains)))
        {
            return;
        }

        // A subject assignment is an explicit resource-level grant. Teachers and
        // reporting managers may create homework for that subject even when their
        // generic UserScope does not separately contain the target division.
        if (await HasTeacherSubjectAccessAsync(standardId, subjectId, targetDivisionIds))
        {
            return;
        }

        // A synthetic aggregate deliberately has no DivisionId: a single matching division
        // must not grant access to a multi-division target outside the user's scope.
        var target = new HomeworkAssignmentEntity(
            GuidGenerator.Create(),
            standardId,
            Guid.Empty,
            string.Empty,
            string.Empty,
            Guid.Empty,
            SubmissionType.OnlineText,
            CurrentTenant.Id,
            educationMediumId: academicMediumId);
        userScopeAccessService.EnsureCanAccess(target, scope, operation: "homework-target");
    }

    private async Task<bool> HasTeacherSubjectAccessAsync(
        Guid standardId,
        Guid subjectId,
        IReadOnlyCollection<Guid> divisionIds)
    {
        var teacherIds = await GetCurrentAccessibleTeacherIdsAsync();
        if (teacherIds.Count == 0)
        {
            return false;
        }

        var assignedSubjectQuery = await assignedSubjectRepository.WithDetailsAsync(
            assignment => assignment.Teachers);
        var hasClassSubjectAssignment = await asyncExecuter.AnyAsync(
            assignedSubjectQuery.Where(assignment =>
                assignment.StandardId == standardId &&
                assignment.SubjectId == subjectId &&
                assignment.Teachers.Any(teacher => teacherIds.Contains(teacher.TeacherId))));
        if (hasClassSubjectAssignment)
        {
            return true;
        }

        if (divisionIds.Count == 0)
        {
            return false;
        }

        var allocations = await teacherSubjectAllocationRepository.GetListAsync(allocation =>
            allocation.StandardId == standardId &&
            allocation.SubjectId == subjectId &&
            divisionIds.Contains(allocation.DivisionId) &&
            allocation.Teachers.Any(teacher => teacherIds.Contains(teacher.TeacherId)));
        var allocatedDivisionIds = allocations.Select(allocation => allocation.DivisionId).ToHashSet();

        // Multi-division homework must be authorized for every selected division.
        return divisionIds.All(allocatedDivisionIds.Contains);
    }

    private async Task<HashSet<Guid>> GetCurrentAccessibleTeacherIdsAsync()
    {
        var teacherIds = new HashSet<Guid>();
        if (!CurrentUser.Id.HasValue)
        {
            return teacherIds;
        }
        if (!await asyncExecuter.AnyAsync((await userRepository.GetQueryableAsync())
                .Where(user => user.Id == CurrentUser.Id.Value)))
        {
            return teacherIds;
        }

        teacherIds.Add(CurrentUser.Id.Value);
        var employeeId = await asyncExecuter.FirstOrDefaultAsync((await employeeRepository.GetQueryableAsync())
            .Where(candidate => candidate.UserId == CurrentUser.Id.Value)
            .Select(candidate => (Guid?)candidate.Id));
        if (employeeId.HasValue)
        {
            teacherIds.Add(employeeId.Value);
        }

        teacherIds.UnionWith(await reportingManagerAccessService
            .GetReporteeEmployeeIdsAsync(CurrentUser.Id.Value));
        return teacherIds;
    }

    private bool IsAdminUser()
    {
        return CurrentUser.Roles.Any(role =>
            string.Equals(role, "admin", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(role, "administrator", StringComparison.OrdinalIgnoreCase)) ||
            CurrentUser.IsInRole("admin") ||
            CurrentUser.IsInRole("administrator");
    }

    private async Task<IQueryable<HomeworkAssignmentEntity>> GetCurrentTeacherSubjectOwnedHomeworkQueryAsync(
        IQueryable<HomeworkAssignmentEntity> unscopedQuery)
    {
        var teacherIds = await GetCurrentAccessibleTeacherIdsAsync();
        if (teacherIds.Count == 0)
        {
            return unscopedQuery.Where(homework => false);
        }

        var ids = teacherIds.ToArray();
        var assignedSubjects = await assignedSubjectRepository.GetQueryableAsync();
        var allocations = await teacherSubjectAllocationRepository.GetQueryableAsync();
        return unscopedQuery.Where(homework =>
            assignedSubjects.Any(assignment => assignment.StandardId == homework.StandardId &&
                assignment.SubjectId == homework.SubjectId &&
                assignment.Teachers.Any(teacher => Enumerable.Contains(ids, teacher.TeacherId))) ||
            (homework.DivisionSchedules.Any() && homework.DivisionSchedules.All(schedule =>
                allocations.Any(allocation => allocation.StandardId == homework.StandardId &&
                    allocation.SubjectId == homework.SubjectId && allocation.DivisionId == schedule.DivisionId &&
                    allocation.Teachers.Any(teacher => Enumerable.Contains(ids, teacher.TeacherId))))));
    }
}
