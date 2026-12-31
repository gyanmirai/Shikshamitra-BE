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
    private async Task<AssignmentHierarchy> ValidateAndResolveHierarchyAsync(
        Guid academicMediumId,
        CreateAssignmentV2Dto input)
    {
        var medium = await mediumRepository.FindAsync(academicMediumId)
            ?? throw new BusinessException(HomeworkAssignmentErrorCodes.AcademicMediumNotFound)
                .WithData("AcademicMediumId", academicMediumId);
        var board = await boardRepository.FindAsync(medium.EducationBoardId)
            ?? throw new BusinessException(HomeworkAssignmentErrorCodes.InvalidAcademicHierarchy);
        var academicYearId = input.AcademicYearId ?? board.AcademicYearId;
        if (academicYearId != board.AcademicYearId ||
            await academicYearRepository.FindAsync(academicYearId) == null)
        {
            throw new BusinessException(HomeworkAssignmentErrorCodes.InvalidAcademicHierarchy)
                .WithData("AcademicYearId", academicYearId);
        }

        var standard = await standardRepository.FindAsync(input.StandardId)
            ?? throw new BusinessException(HomeworkAssignmentErrorCodes.InvalidAcademicHierarchy)
                .WithData("StandardId", input.StandardId);
        var stage = await mediumStageRepository.FindAsync(standard.EducationMediumStageId);
        if (stage == null || stage.EducationMediumId != academicMediumId)
        {
            throw new BusinessException(HomeworkAssignmentErrorCodes.InvalidAcademicHierarchy)
                .WithData("StandardId", input.StandardId)
                .WithData("AcademicMediumId", academicMediumId);
        }

        var subject = await subjectRepository.FindAsync(input.SubjectId);
        if (subject == null || subject.EducationMediumId != academicMediumId)
        {
            throw new BusinessException(HomeworkAssignmentErrorCodes.InvalidAcademicHierarchy)
                .WithData("SubjectId", input.SubjectId)
                .WithData("AcademicMediumId", academicMediumId);
        }

        var assignedSubject = await assignedSubjectRepository.FindAsync(row =>
            row.StandardId == input.StandardId && row.SubjectId == input.SubjectId);
        if (assignedSubject == null)
        {
            throw new BusinessException(HomeworkAssignmentErrorCodes.InvalidAcademicHierarchy)
                .WithData("StandardId", input.StandardId)
                .WithData("SubjectId", input.SubjectId);
        }

        var chapterIds = input.ChapterIds?.Distinct().ToList() ?? [];
        if (chapterIds.Count > 0)
        {
            var validChapterCount = await chapterRepository.CountAsync(chapter =>
                chapterIds.Contains(chapter.Id) && chapter.AssignedSubjectId == assignedSubject.Id);
            if (validChapterCount != chapterIds.Count)
            {
                throw new BusinessException(HomeworkAssignmentErrorCodes.InvalidAcademicHierarchy)
                    .WithData("ChapterIds", string.Join(",", chapterIds));
            }
        }

        return new AssignmentHierarchy(
            academicYearId,
            board.Id,
            medium.Id,
            stage.Id);
    }

    private static EffectiveAssignmentSettings ResolveEffectiveSettings(
        CreateAssignmentV2Dto input,
        AssignmentType assignmentType)
    {
        var submissionType = input.SubmissionType.HasValue
            ? (SubmissionType) input.SubmissionType.Value
            : assignmentType.DefaultSubmissionType ?? SubmissionType.OnlineText;
        if (!Enum.IsDefined(submissionType))
        {
            throw new BusinessException(HomeworkAssignmentErrorCodes.InvalidSubmissionType);
        }

        var evaluationRequired = input.EvaluationRequired ?? assignmentType.EvaluationRequired;
        var evaluationMethod = input.EvaluationMethod.HasValue
            ? (EvaluationMethod?) input.EvaluationMethod.Value
            : assignmentType.DefaultEvaluationMethod;
        if (!evaluationRequired)
        {
            evaluationMethod = EvaluationMethod.NoEvaluation;
        }
        else if (!evaluationMethod.HasValue || evaluationMethod == EvaluationMethod.NoEvaluation)
        {
            throw new BusinessException(HomeworkAssignmentErrorCodes.EvaluationMethodRequired);
        }
        else if (!Enum.IsDefined(evaluationMethod.Value))
        {
            throw new BusinessException(HomeworkAssignmentErrorCodes.InvalidEvaluationMethod);
        }
        else if (evaluationMethod is EvaluationMethod.Grade or EvaluationMethod.Checklist)
        {
            throw new BusinessException(HomeworkAssignmentErrorCodes.UnsupportedEvaluationPersistence)
                .WithData("EvaluationMethod", evaluationMethod);
        }

        if (evaluationMethod != EvaluationMethod.Marks && input.TotalMarks.HasValue)
        {
            throw new BusinessException(HomeworkAssignmentErrorCodes.IncompatibleEvaluationMarks)
                .WithData("EvaluationMethod", evaluationMethod);
        }

        var totalMarks = input.TotalMarks ?? assignmentType.DefaultMarks ?? 0;
        if (totalMarks < 0 ||
            (evaluationRequired && evaluationMethod == EvaluationMethod.Marks && totalMarks <= 0) ||
            (!evaluationRequired && input.TotalMarks.HasValue))
        {
            throw new BusinessException(HomeworkAssignmentErrorCodes.InvalidDefaultMarks);
        }

        if (!evaluationRequired || evaluationMethod != EvaluationMethod.Marks)
        {
            totalMarks = 0;
        }

        return new EffectiveAssignmentSettings(
            submissionType,
            totalMarks,
            evaluationRequired,
            evaluationMethod);
    }

    private sealed record AssignmentHierarchy(
        Guid AcademicYearId,
        Guid BoardId,
        Guid MediumId,
        Guid MediumStageId);

    private sealed record EffectiveAssignmentSettings(
        SubmissionType SubmissionType,
        decimal TotalMarks,
        bool EvaluationRequired,
        EvaluationMethod? EvaluationMethod);

    private async Task<AssignmentV2Dto> MapToAssignmentDtoAsync(AssignmentEntity a, Guid academicMediumId)
    {
        var standard = await standardRepository.FindAsync(a.StandardId);
        var subject = await subjectRepository.FindAsync(a.SubjectId);

        AssignmentType? assignmentType = null;
        if (a.AssignmentType != null)
            assignmentType = a.AssignmentType;
        else
        {
            assignmentType = await assignmentTypeRepository.FindAsync(a.AssignmentTypeId);
        }

        var divisionIds = a.DivisionSchedules.Select(s => s.DivisionId).ToList();
        var divisionLookup = divisionIds.Any()
            ? (await divisionRepository.GetListAsync(d => divisionIds.Contains(d.Id)))
                .ToDictionary(d => d.Id, d => d.Name)
            : new Dictionary<Guid, string>();

        var createdBy = string.Empty;
        var updatedBy = string.Empty;
        if (a.CreatorId.HasValue)
        {
            var u = await userRepository.FindAsync(a.CreatorId.Value);
            createdBy = u != null ? $"{u.Name} {u.Surname}".Trim() : string.Empty;
        }
        if (a.LastModifierId.HasValue)
        {
            var u = await userRepository.FindAsync(a.LastModifierId.Value);
            updatedBy = u != null ? $"{u.Name} {u.Surname}".Trim() : string.Empty;
        }

        return BuildAssignmentDto(a, academicMediumId,
            standard?.Name ?? string.Empty,
            subject?.Name ?? string.Empty,
            assignmentType,
            divisionLookup,
            createdBy, updatedBy);
    }

    private static AssignmentV2Dto MapToAssignmentDto(
        AssignmentEntity a,
        Guid academicMediumId,
        Dictionary<Guid, string> standardLookup,
        Dictionary<Guid, string> subjectLookup,
        Dictionary<Guid, AssignmentType> typeLookup,
        Dictionary<Guid, string> divisionLookup,
        Dictionary<Guid, string> userLookup
    ) => BuildAssignmentDto(
        a, academicMediumId,
        standardLookup.GetValueOrDefault(a.StandardId, string.Empty),
        subjectLookup.GetValueOrDefault(a.SubjectId, string.Empty),
        typeLookup.GetValueOrDefault(a.AssignmentTypeId),
        divisionLookup,
        a.CreatorId.HasValue ? userLookup.GetValueOrDefault(a.CreatorId.Value, string.Empty) : string.Empty,
        a.LastModifierId.HasValue ? userLookup.GetValueOrDefault(a.LastModifierId.Value, string.Empty) : string.Empty
    );

    private static List<Guid> DeserializeChapterIds(string? chapterIdsJson)
    {
        if (string.IsNullOrWhiteSpace(chapterIdsJson))
        {
            return [];
        }

        try
        {
            return System.Text.Json.JsonSerializer.Deserialize<List<Guid>>(chapterIdsJson) ?? [];
        }
        catch (System.Text.Json.JsonException)
        {
            return [];
        }
    }

    private static AssignmentV2Dto BuildAssignmentDto(
        AssignmentEntity a,
        Guid academicMediumId,
        string standardName,
        string subjectName,
        AssignmentType? assignmentType,
        Dictionary<Guid, string> divisionLookup,
        string createdBy,
        string updatedBy
    )
    {
        var evaluation = AssignmentEvaluationResolver.Resolve(a, assignmentType);
        return new AssignmentV2Dto
    {
        Id = a.Id,
        AcademicYearId = a.AcademicYearId,
        AcademicMediumId = academicMediumId,
        StandardId = a.StandardId,
        StandardName = standardName,
        SubjectId = a.SubjectId,
        SubjectName = subjectName,
        Title = a.Title,
        AssignmentTypeId = a.AssignmentTypeId,
        AssignmentTypeName = assignmentType?.Name ?? string.Empty,
        DefaultSubmissionType = assignmentType?.DefaultSubmissionType.HasValue == true ? (int) assignmentType.DefaultSubmissionType.Value : null,
        DefaultMarks = assignmentType?.DefaultMarks,
        DefaultDueDays = assignmentType?.DefaultDueDays,
        EvaluationRequired = evaluation.IsRequired,
        EvaluationMethod = (int) evaluation.Method,
        DefaultEvaluationMethod = assignmentType?.DefaultEvaluationMethod.HasValue == true ? (int) assignmentType.DefaultEvaluationMethod.Value : null,
        AssignmentTypeStatus = assignmentType != null ? (int) assignmentType.Status : null,
        TotalMarks = a.TotalMarks,
        Description = a.Description,
        Attachment = AssignmentAttachmentSerializer.ReadSingle(a.AttachmentsJson),
        ChapterIds = DeserializeChapterIds(a.ChapterIdsJson),
        SubmissionType = (int) a.SubmissionType,
        Status = (int) a.Status,
        DivisionSchedules = a.DivisionSchedules
            .Select(s => new AssignmentV2DivisionScheduleDto
            {
                DivisionId = s.DivisionId,
                DivisionName = divisionLookup.GetValueOrDefault(s.DivisionId, string.Empty),
                PublishAt = LearningTaskScheduleTimestamp.FromUtcStorage(s.PublishDate),
                DueAt = LearningTaskScheduleTimestamp.FromUtcStorage(s.DueDate),
                IsPublished = s.IsPublished,
            })
            .ToList(),
        CreatedAt = a.CreationTime,
        CreatedBy = createdBy,
        UpdatedAt = a.LastModificationTime ?? a.CreationTime,
        UpdatedBy = updatedBy,
    };
    }
}
