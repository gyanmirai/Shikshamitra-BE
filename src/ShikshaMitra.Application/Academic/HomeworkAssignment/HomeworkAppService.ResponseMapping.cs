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
    private async Task<HomeworkDto> MapToHomeworkDtoAsync(HomeworkAssignmentEntity h, Guid academicMediumId)
    {
        var standardName = string.Empty;
        var subjectName = string.Empty;
        string? chapterName = null;
        var chapterIds = new List<Guid>();
        var chapterNames = new List<string>();
        HomeworkType? hwType = null;
        var divisionLookup = new Dictionary<Guid, string>();
        var createdBy = string.Empty;
        var updatedBy = string.Empty;

        var standard = await standardRepository.FindAsync(h.StandardId);
        standardName = standard?.Name ?? string.Empty;

        var subject = await subjectRepository.FindAsync(h.SubjectId);
        if (subject == null)
        {
            // Fallback: SubjectId might actually be an AssignedSubject.Id
            var assignedSubject = await assignedSubjectRepository.FindAsync(h.SubjectId);
            if (assignedSubject != null)
                subject = await subjectRepository.FindAsync(assignedSubject.SubjectId);
        }
        subjectName = subject?.Name ?? string.Empty;

        if (!string.IsNullOrWhiteSpace(h.ChapterIdsJson))
        {
            try
            {
                var ids = System.Text.Json.JsonSerializer.Deserialize<List<Guid>>(h.ChapterIdsJson);
                if (ids != null) chapterIds.AddRange(ids);
            }
            catch { }
        }

        if (chapterIds.Count == 0 && h.ChapterId.HasValue)
        {
            chapterIds.Add(h.ChapterId.Value);
        }

        if (chapterIds.Any())
        {
            var chapters = await chapterRepository.GetListAsync(c => chapterIds.Contains(c.Id));
            var chapterMap = chapters.ToDictionary(c => c.Id, c => c.ChapterName);
            foreach (var id in chapterIds)
            {
                if (chapterMap.TryGetValue(id, out var name))
                {
                    chapterNames.Add(name);
                }
            }
            chapterName = string.Join(", ", chapterNames);
        }

        if (h.HomeworkTypeId.HasValue)
        {
            hwType = await homeworkTypeRepository.FindAsync(h.HomeworkTypeId.Value);
        }

        var divisionIds = h.DivisionSchedules.Select(s => s.DivisionId).ToList();
        if (divisionIds.Any())
        {
            var divisions = await divisionRepository.GetListAsync(d => divisionIds.Contains(d.Id));
            divisionLookup = divisions.ToDictionary(d => d.Id, d => d.Name);
        }

        if (h.CreatorId.HasValue)
        {
            var creator = await userRepository.FindAsync(h.CreatorId.Value);
            createdBy = GetUserDisplayName(creator);
        }

        if (h.LastModifierId.HasValue)
        {
            var updater = await userRepository.FindAsync(h.LastModifierId.Value);
            updatedBy = GetUserDisplayName(updater);
        }
        var submissionSummary = (await GetHomeworkSubmissionSummariesAsync([h.Id])).GetValueOrDefault(h.Id);

        return BuildHomeworkDto(h, academicMediumId, standardName, subjectName, chapterName,
            chapterIds, chapterNames, hwType, divisionLookup, createdBy, updatedBy,
            submissionSummary);
    }

    private static string GetUserDisplayName(IdentityUser? user)
    {
        if (user == null)
            return string.Empty;

        var fullName = $"{user.Name} {user.Surname}".Trim();
        return string.IsNullOrWhiteSpace(fullName) ? user.UserName : fullName;
    }

    private static HomeworkDto MapToHomeworkDto(
        HomeworkAssignmentEntity h,
        Guid academicMediumId,
        Dictionary<Guid, string> standardLookup,
        Dictionary<Guid, string> subjectLookup,
        Dictionary<Guid, string> chapterLookup,
        Dictionary<Guid, HomeworkType> hwTypeLookup,
        Dictionary<Guid, string> divisionLookup,
        Dictionary<Guid, string> userLookup,
        LearningTaskSubmissionSummary? submissionSummary = null
    )
    {
        var standardName = standardLookup.GetValueOrDefault(h.StandardId, string.Empty);
        var subjectName = subjectLookup.GetValueOrDefault(h.SubjectId, string.Empty);

        var chapterIds = new List<Guid>();
        if (!string.IsNullOrWhiteSpace(h.ChapterIdsJson))
        {
            try
            {
                chapterIds = System.Text.Json.JsonSerializer.Deserialize<List<Guid>>(h.ChapterIdsJson) ?? new List<Guid>();
            }
            catch { }
        }
        if (chapterIds.Count == 0 && h.ChapterId.HasValue)
        {
            chapterIds.Add(h.ChapterId.Value);
        }

        var chapterNames = chapterIds
            .Select(id => chapterLookup.GetValueOrDefault(id))
            .Where(name => name != null).Select(name => name!)
            .ToList()!;

        string? chapterName = chapterNames.Any() ? string.Join(", ", chapterNames) : null;

        var hwType = h.HomeworkTypeId.HasValue
            ? hwTypeLookup.GetValueOrDefault(h.HomeworkTypeId.Value)
            : null;
        var createdBy = h.CreatorId.HasValue
            ? userLookup.GetValueOrDefault(h.CreatorId.Value, string.Empty)
            : string.Empty;
        var updatedBy = h.LastModifierId.HasValue
            ? userLookup.GetValueOrDefault(h.LastModifierId.Value, string.Empty)
            : string.Empty;

        return BuildHomeworkDto(h, academicMediumId, standardName, subjectName, chapterName,
            chapterIds, chapterNames, hwType, divisionLookup, createdBy, updatedBy,
            submissionSummary);
    }

    private static HomeworkDto BuildHomeworkDto(
        HomeworkAssignmentEntity h,
        Guid academicMediumId,
        string standardName,
        string subjectName,
        string? chapterName,
        List<Guid> chapterIds,
        List<string> chapterNames,
        HomeworkType? homeworkType,
        Dictionary<Guid, string> divisionLookup,
        string createdBy,
        string updatedBy,
        LearningTaskSubmissionSummary? submissionSummary = null
    ) => new()
    {
        Id = h.Id,
        AcademicMediumId = academicMediumId,
        StandardId = h.StandardId,
        StandardName = standardName,
        SubjectId = h.SubjectId,
        SubjectName = subjectName,
        ChapterId = h.ChapterId == Guid.Empty ? null : h.ChapterId,
        ChapterName = chapterName,
        ChapterIds = chapterIds,
        ChapterNames = chapterNames,
        Title = h.Title,
        HomeworkTypeId = h.HomeworkTypeId ?? Guid.Empty,
        HomeworkTypeName = homeworkType?.Name ?? string.Empty,
        DefaultSubmissionType = homeworkType?.DefaultSubmissionType.HasValue == true ? (int) homeworkType.DefaultSubmissionType.Value : null,
        DefaultMarks = homeworkType?.DefaultMarks,
        DefaultDueDays = homeworkType?.DefaultDueDays,
        EvaluationRequired = homeworkType?.EvaluationRequired ?? true,
        DefaultEvaluationMethod = homeworkType?.DefaultEvaluationMethod.HasValue == true ? (int) homeworkType.DefaultEvaluationMethod.Value : null,
        HomeworkTypeStatus = homeworkType != null ? (int) homeworkType.Status : null,
        Description = h.Description,
        Attachment = h.DocumentUrl,
        SubmissionType = (int) h.SubmissionType,
        Status = (int) h.Status,
        TotalStudents = submissionSummary?.TotalStudents ?? 0,
        SubmittedCount = submissionSummary?.SubmittedCount ?? 0,
        PendingCount = submissionSummary?.PendingCount ?? 0,
        LateCount = submissionSummary?.LateCount ?? 0,
        CheckedCount = submissionSummary?.CheckedCount ?? 0,
        EvaluationPendingCount = submissionSummary?.EvaluationPendingCount ?? 0,
        DivisionSchedules = h.DivisionSchedules
            .Select(s => new HomeworkDivisionScheduleDto
            {
                DivisionId = s.DivisionId,
                DivisionName = divisionLookup.GetValueOrDefault(s.DivisionId, string.Empty),
                PublishAt = LearningTaskScheduleTimestamp.FromUtcStorage(s.PublishDate),
                DueAt = LearningTaskScheduleTimestamp.FromUtcStorage(s.DueDate),
                IsPublished = s.IsPublished,
            })
            .ToList(),
        CreatedAt = h.CreationTime,
        CreatedBy = createdBy,
        UpdatedAt = h.LastModificationTime ?? h.CreationTime,
        UpdatedBy = updatedBy,
    };

    private sealed record LearningTaskSubmissionSummary(
        int TotalStudents,
        int SubmittedCount,
        int PendingCount,
        int LateCount,
        int CheckedCount,
        int EvaluationPendingCount
    );
}
