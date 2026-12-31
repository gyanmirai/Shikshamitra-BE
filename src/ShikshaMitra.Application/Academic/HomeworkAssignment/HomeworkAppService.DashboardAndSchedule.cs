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
    private async Task<List<LearningTaskDashboardItemDto>> BuildHomeworkDashboardRowsAsync(List<HomeworkAssignmentEntity> homeworks)
    {
        var standardIds = homeworks.Select(h => h.StandardId).Distinct().ToList();
        var subjectIds = homeworks.Select(h => h.SubjectId).Distinct().ToList();
        var divisionIds = homeworks.SelectMany(h => h.DivisionSchedules.Select(s => s.DivisionId)).Distinct().ToList();
        var homeworkIds = homeworks.Select(h => h.Id).Distinct().ToList();

        var standards = standardIds.Count == 0 ? [] : await standardRepository.GetListAsync(s => standardIds.Contains(s.Id));
        var subjects = subjectIds.Count == 0 ? [] : await subjectRepository.GetListAsync(s => subjectIds.Contains(s.Id));
        var divisions = divisionIds.Count == 0 ? [] : await divisionRepository.GetListAsync(d => divisionIds.Contains(d.Id));
        var submissionLookup = await GetHomeworkSubmissionSummariesAsync(homeworkIds);

        var standardLookup = standards.ToDictionary(s => s.Id, s => s.Name);
        var subjectLookup = subjects.ToDictionary(s => s.Id, s => s.Name);
        var divisionLookup = divisions.ToDictionary(d => d.Id, d => d.Name);
        return homeworks.Select(homework =>
        {
            var submissionSummary = submissionLookup.GetValueOrDefault(homework.Id);
            var schedules = homework.DivisionSchedules.ToList();
            var dueAt = schedules
                .Where(s => s.IsPublished)
                .Select(s => (DateTime?)s.DueDate)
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
                Id = homework.Id,
                TaskType = "homework",
                Title = homework.Title,
                StandardId = homework.StandardId,
                StandardName = standardLookup.GetValueOrDefault(homework.StandardId, string.Empty),
                SubjectId = homework.SubjectId,
                SubjectName = subjectLookup.GetValueOrDefault(homework.SubjectId, string.Empty),
                Status = (int)homework.Status,
                StatusLabel = homework.Status.ToString(),
                NextPublishAt = publishAt,
                NextDueAt = dueAt,
                PublishedDivisionCount = schedules.Count(s => s.IsPublished),
                TotalDivisionCount = schedules.Count,
                SubmittedCount = submissionSummary?.SubmittedCount ?? 0,
                LateCount = submissionSummary?.LateCount ?? 0,
                EvaluationPendingCount = submissionSummary?.EvaluationPendingCount ?? 0,
                DivisionIds = schedules.Select(s => s.DivisionId).Distinct().ToList(),
                DivisionNames = schedules.Select(s => divisionLookup.GetValueOrDefault(s.DivisionId, string.Empty)).Where(n => !string.IsNullOrWhiteSpace(n)).Distinct().ToList()
            };
        }).ToList();
    }

    private async Task<HomeworkAcademicScope> GetHomeworkAcademicScopeAsync(Guid? academicMediumId, Guid standardId)
    {
        var standards = await standardRepository.GetQueryableAsync();
        if (academicMediumId is Guid mediumId)
            standards = standards.Where(standard => standard.EducationMediumStage.EducationMediumId == mediumId);
        return await asyncExecuter.SingleOrDefaultAsync(standards.Where(standard => standard.Id == standardId)
            .Select(standard => new HomeworkAcademicScope(
                standard.EducationMediumStage.EducationMedium.EducationBoard.AcademicYearId,
                standard.EducationMediumStage.EducationMedium.EducationBoardId,
                standard.EducationMediumStage.EducationMediumId,
                standard.EducationMediumStageId)))
            ?? throw new BusinessException(HomeworkAssignmentErrorCodes.AccessDenied);
    }

    private sealed record HomeworkAcademicScope(Guid AcademicYearId, Guid EducationBoardId, Guid EducationMediumId,
        Guid EducationMediumStageId);

    private async Task ValidateHomeworkScheduleDatesAsync(
        Guid academicMediumId,
        Guid standardId,
        IEnumerable<CreateHomeworkDivisionScheduleDto> schedules)
    {
        var rows = schedules.ToList();
        if (rows.Count == 0)
        {
            throw new UserFriendlyException("Select at least one division schedule before saving this homework.");
        }

        if (rows.Any(x => x.DivisionId == Guid.Empty))
        {
            throw new UserFriendlyException("Division is required for every homework schedule row.");
        }

        var divisionIds = rows.Select(row => row.DivisionId).Distinct().ToList();
        var divisions = await divisionRepository.GetListAsync(division => divisionIds.Contains(division.Id));
        var divisionLookup = divisions.ToDictionary(division => division.Id, division => division.Name);
        var calendarDays = await ReadHomeworkDueDateCandidatesAsync(academicMediumId, standardId,
            rows.Select(row => (row.DivisionId, row.DueAt)));

        foreach (var row in rows)
        {
            var divisionName = divisionLookup.GetValueOrDefault(row.DivisionId, "selected division");
            if (!row.PublishAt.HasValue)
            {
                throw new UserFriendlyException($"Publish Date is required for {divisionName}.");
            }

            if (row.DueAt <= row.PublishAt.Value)
            {
                throw new UserFriendlyException(
                    $"Due Date must be after Publish Date for {divisionName}. Publish Date: {LearningTaskScheduleTimestamp.ToSchoolTime(row.PublishAt.Value):dd/MM/yyyy HH:mm}; Due Date: {LearningTaskScheduleTimestamp.ToSchoolTime(row.DueAt):dd/MM/yyyy HH:mm}.");
            }

            EnsureHomeworkDueDateAllowed(calendarDays, standardId, row.DivisionId, row.DueAt, divisionName);
        }
    }

    private async Task ValidateExistingHomeworkScheduleDatesAsync(HomeworkAssignmentEntity homework)
    {
        var calendarDays = await ReadHomeworkDueDateCandidatesAsync(homework.EducationMediumId ?? Guid.Empty, homework.StandardId,
            homework.DivisionSchedules.Select(row => (row.DivisionId, row.DueDate)));
        foreach (var row in homework.DivisionSchedules)
        {
            EnsureHomeworkDueDateAllowed(calendarDays, homework.StandardId, row.DivisionId, row.DueDate);
        }
    }

    private async Task EnsureHomeworkCanCloseAsync(Guid homeworkId)
    {
        var pendingCount = await studentSubmissionRepository.CountAsync(s =>
            s.HomeworkAssignmentId == homeworkId &&
            (s.Status == SubmissionStatus.Submitted ||
             s.Status == SubmissionStatus.Late ||
             s.Status == SubmissionStatus.NeedsReview ||
             s.Status == SubmissionStatus.Draft));

        if (pendingCount > 0)
        {
            throw new BusinessException("ShikshaMitra.Homework:CannotCloseWithPendingSubmissions")
                .WithData("HomeworkId", homeworkId)
                .WithData("PendingSubmissions", pendingCount);
        }
    }
}
