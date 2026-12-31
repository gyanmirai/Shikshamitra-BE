using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Academic.Calendar;
using ShikshaMitra.Academic.Curriculum;
using ShikshaMitra.Academic.Curriculum.Settings;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.TenantSettings.AcademicSetups.Divisions;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.EducationMediums;
using ShikshaMitra.TenantSettings.Standards;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.Linq;
using Volo.Abp.Uow;

namespace ShikshaMitra.Academic.HomeworkAssignment;

public partial class AssignmentV2AppService
{
    private async Task<UserScopeContext> GetCurrentScopeAsync()
    {
        if (!CurrentUser.Id.HasValue)
        {
            throw new BusinessException(HomeworkAssignmentErrorCodes.AccessDenied);
        }

        return await userScopeService.GetUserScopeAsync(CurrentUser.Id.Value);
    }

    internal static IQueryable<AssignmentEntity> ApplyAssignmentScope(
        IQueryable<AssignmentEntity> query,
        UserScopeContext scope)
    {
        if (scope.IsAdmin || scope.HasTenantWideScope())
        {
            return query;
        }

        if (!scope.HasAnyAccess)
        {
            return query.Where(_ => false);
        }

        return query.Where(assignment =>
            assignment.AcademicYearId.HasValue &&
            assignment.EducationBoardId.HasValue &&
            assignment.EducationMediumId.HasValue &&
            assignment.EducationMediumStageId.HasValue &&
            (scope.AcademicYearIds.Contains(assignment.AcademicYearId.Value) ||
             scope.WildcardBoardAcademicYearIds.Contains(assignment.AcademicYearId.Value)) &&
            (scope.WildcardBoardAcademicYearIds.Contains(assignment.AcademicYearId.Value) ||
             scope.WildcardMediumBoardIds.Contains(assignment.EducationBoardId.Value) ||
             scope.WildcardMediumStageMediumIds.Contains(assignment.EducationMediumId.Value) ||
             scope.WildcardStandardMediumStageIds.Contains(assignment.EducationMediumStageId.Value) ||
             scope.WildcardDivisionStandardIds.Contains(assignment.StandardId) ||
             assignment.DivisionSchedules.All(schedule => scope.DivisionIds.Contains(schedule.DivisionId))));
    }

    private async Task EnsureCurrentUserCanAccessTargetAsync(
        AssignmentHierarchy hierarchy,
        Guid standardId,
        IEnumerable<Guid> divisionIds)
    {
        var scope = await GetCurrentScopeAsync();
        if (scope.IsAdmin || scope.HasTenantWideScope())
        {
            return;
        }

        var accessible = AssignmentScopePolicy.CanAccessAggregate(
            scope,
            hierarchy.AcademicYearId,
            hierarchy.BoardId,
            hierarchy.MediumId,
            hierarchy.MediumStageId,
            standardId,
            divisionIds);

        if (!accessible)
        {
            throw new BusinessException(HomeworkAssignmentErrorCodes.AccessDenied)
                .WithData("Operation", "assignment-target");
        }
    }

    private async Task EnsureCurrentUserCanAccessAssignmentAsync(
        AssignmentEntity assignment,
        string operation)
    {
        var scope = await GetCurrentScopeAsync();
        if (scope.IsAdmin || scope.HasTenantWideScope())
        {
            return;
        }

        if (!AssignmentScopePolicy.CanAccessAggregate(scope, assignment))
        {
            throw new BusinessException(HomeworkAssignmentErrorCodes.AccessDenied)
                .WithData("AssignmentId", assignment.Id)
                .WithData("Operation", operation);
        }
    }

    private async Task<List<LearningTaskDashboardItemDto>> BuildAssignmentDashboardRowsAsync(List<AssignmentEntity> assignments)
    {
        var standardIds = assignments.Select(a => a.StandardId).Distinct().ToList();
        var subjectIds = assignments.Select(a => a.SubjectId).Distinct().ToList();
        var divisionIds = assignments.SelectMany(a => a.DivisionSchedules.Select(s => s.DivisionId)).Distinct().ToList();
        var assignmentIds = assignments.Select(a => a.Id).Distinct().ToList();

        var standards = standardIds.Count == 0 ? [] : await standardRepository.GetListAsync(s => standardIds.Contains(s.Id));
        var subjects = subjectIds.Count == 0 ? [] : await subjectRepository.GetListAsync(s => subjectIds.Contains(s.Id));
        var divisions = divisionIds.Count == 0 ? [] : await divisionRepository.GetListAsync(d => divisionIds.Contains(d.Id));
        var submissions = assignmentIds.Count == 0
            ? []
            : await studentSubmissionRepository.GetListAsync(s => s.AssignmentId.HasValue && assignmentIds.Contains(s.AssignmentId.Value));

        var standardLookup = standards.ToDictionary(s => s.Id, s => s.Name);
        var subjectLookup = subjects.ToDictionary(s => s.Id, s => s.Name);
        var divisionLookup = divisions.ToDictionary(d => d.Id, d => d.Name);
        var submissionsByAssignment = submissions
            .GroupBy(s => s.AssignmentId!.Value)
            .ToDictionary(g => g.Key, g => g.ToList());

        return assignments.Select(assignment =>
        {
            submissionsByAssignment.TryGetValue(assignment.Id, out var taskSubmissions);
            taskSubmissions ??= [];
            var schedules = assignment.DivisionSchedules.ToList();
            var dueAt = schedules
                .Where(s => s.IsPublished)
                .Select(s => (DateTime?) s.DueDate)
                .OrderBy(d => d)
                .FirstOrDefault();
            var publishAt = schedules
                .Where(s => !s.IsPublished)
                .Select(s => s.PublishDate)
                .Where(d => d.HasValue)
                .OrderBy(d => d)
                .FirstOrDefault();

            return new LearningTaskDashboardItemDto
            {
                Id = assignment.Id,
                TaskType = "assignment",
                Title = assignment.Title,
                StandardId = assignment.StandardId,
                StandardName = standardLookup.GetValueOrDefault(assignment.StandardId, string.Empty),
                SubjectId = assignment.SubjectId,
                SubjectName = subjectLookup.GetValueOrDefault(assignment.SubjectId, string.Empty),
                Status = (int) assignment.Status,
                StatusLabel = assignment.Status.ToString(),
                NextPublishAt = publishAt,
                NextDueAt = dueAt,
                PublishedDivisionCount = schedules.Count(s => s.IsPublished),
                TotalDivisionCount = schedules.Count,
                SubmittedCount = taskSubmissions.Count(s => s.Status is SubmissionStatus.Submitted or SubmissionStatus.Late or SubmissionStatus.Reviewed),
                LateCount = taskSubmissions.Count(s => s.Status == SubmissionStatus.Late),
                EvaluationPendingCount = IsEvaluationRequired(assignment)
                    ? taskSubmissions.Count(s => s.Status is SubmissionStatus.Submitted or SubmissionStatus.Late or SubmissionStatus.NeedsReview)
                    : 0,
                DivisionIds = schedules.Select(s => s.DivisionId).Distinct().ToList(),
                DivisionNames = schedules.Select(s => divisionLookup.GetValueOrDefault(s.DivisionId, string.Empty)).Where(n => !string.IsNullOrWhiteSpace(n)).Distinct().ToList()
            };
        }).ToList();
    }

    private static bool IsEvaluationRequired(AssignmentEntity assignment) =>
        AssignmentEvaluationResolver.Resolve(assignment, assignment.AssignmentType).IsRequired;

    private async Task ValidateAssignmentScheduleDatesAsync(
        Guid academicYearId,
        Guid standardId,
        IEnumerable<CreateAssignmentV2DivisionScheduleDto> schedules)
    {
        var rows = schedules.ToList();
        await assignmentManager.ValidateAssignmentAsync(
            academicYearId,
            standardId,
            rows.Select(row => (row.DivisionId, row.PublishAt, row.DueAt)).ToList());
        var calendarDays = await ReadAssignmentDueDateCandidatesAsync(academicYearId, rows.Select(row => row.DueAt));

        foreach (var row in rows)
        {
            EnsureAssignmentDueDateAllowed(calendarDays, standardId, row.DivisionId, row.DueAt);
        }
    }

    private async Task ValidateExistingAssignmentScheduleDatesAsync(AssignmentEntity assignment)
    {
        if (!assignment.AcademicYearId.HasValue) return;
        var calendarDays = await ReadAssignmentDueDateCandidatesAsync(assignment.AcademicYearId.Value,
            assignment.DivisionSchedules.Select(row => row.DueDate));
        foreach (var row in assignment.DivisionSchedules)
        {
            EnsureAssignmentDueDateAllowed(calendarDays, assignment.StandardId, row.DivisionId, row.DueDate);
        }
    }

    private async Task EnsureAssignmentCanCloseAsync(Guid assignmentId)
    {
        var assignment = await assignmentRepository.GetAsync(assignmentId);
        if (assignment.SubmissionType == SubmissionType.NoSubmissionRequired ||
            !IsEvaluationRequired(assignment))
        {
            return;
        }

        var pendingCount = await studentSubmissionRepository.CountAsync(s =>
            s.AssignmentId == assignmentId &&
            (s.Status == SubmissionStatus.Submitted ||
             s.Status == SubmissionStatus.Late ||
             s.Status == SubmissionStatus.NeedsReview ||
             s.Status == SubmissionStatus.Draft));

        if (pendingCount > 0)
        {
            throw new BusinessException("ShikshaMitra.Assignment:CannotCloseWithPendingSubmissions")
                .WithData("AssignmentId", assignmentId)
                .WithData("PendingSubmissions", pendingCount);
        }
    }
}
