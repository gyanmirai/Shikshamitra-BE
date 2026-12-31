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

[Authorize]
[RemoteService(IsEnabled = false)]
public partial class AssignmentV2AppService(
    IRepository<AssignmentEntity, Guid> assignmentRepository,
    IRepository<AssignmentDivisionSchedule, Guid> scheduleRepository,
    IDivisionRepository divisionRepository,
    IRepository<Standard, Guid> standardRepository,
    IRepository<Subject, Guid> subjectRepository,
    IAssignmentTypeRepository assignmentTypeRepository,
    IRepository<IdentityUser, Guid> userRepository,
    IUserScopeService userScopeService,
    AssignmentManager assignmentManager,
    IAsyncQueryableExecuter asyncExecuter,
    IRepository<StudentSubmissionEntity, Guid> studentSubmissionRepository,
    IRepository<AcademicCalendarDay, Guid> calendarDayRepository,
    IRepository<AcademicCalendar, Guid> calendarRepository,
    IRepository<AcademicYear, Guid> academicYearRepository,
    IRepository<EducationBoard, Guid> boardRepository,
    IRepository<EducationMedium, Guid> mediumRepository,
    IRepository<EducationMediumStage, Guid> mediumStageRepository,
    IRepository<AssignedSubject, Guid> assignedSubjectRepository,
    IRepository<AssignedSubjectChapter, Guid> chapterRepository,
    LearningTaskEnrollmentEligibility eligibility
) : ApplicationService, IAssignmentV2AppService
{

    // ─────────────────────────────────────────────────────────────────────
    // CREATE
    // ─────────────────────────────────────────────────────────────────────

    [Authorize(ShikshaMitraSubmodulePermissions.Academics.HomeworkAndAssignment_LearningTasks.Add)]
    public async Task<AssignmentV2CreateResponseDto> CreateAsync(
        Guid academicMediumId,
        CreateAssignmentV2Dto input,
        string? attachmentBlobName
    )
    {
        if (academicMediumId == Guid.Empty)
            throw new BusinessException("ShikshaMitra.Assignment:InvalidAcademicMedium");

        var assignmentType = await assignmentManager.ValidateAssignmentTypeAsync(
            input.AssignmentTypeId,
            academicMediumId);
        var hierarchy = await ValidateAndResolveHierarchyAsync(academicMediumId, input);
        await ValidateAssignmentScheduleDatesAsync(
            hierarchy.AcademicYearId,
            input.StandardId,
            input.DivisionSchedules);
        var settings = ResolveEffectiveSettings(input, assignmentType);
        await EnsureCurrentUserCanAccessTargetAsync(
            hierarchy,
            input.StandardId,
            input.DivisionSchedules.Select(schedule => schedule.DivisionId));

        var assignment = new AssignmentEntity(
            GuidGenerator.Create(),
            input.StandardId,
            input.SubjectId,
            input.Title.Trim(),
            input.Description.Trim(),
            input.AssignmentTypeId,
            settings.SubmissionType,
            settings.TotalMarks,
            CurrentTenant.Id,
            academicYearId: hierarchy.AcademicYearId,
            attachmentsJson: AssignmentAttachmentSerializer.Canonicalize(attachmentBlobName),
            educationBoardId: hierarchy.BoardId,
            educationMediumId: hierarchy.MediumId,
            educationMediumStageId: hierarchy.MediumStageId,
            evaluationRequired: settings.EvaluationRequired,
            evaluationMethod: settings.EvaluationMethod
        );

        foreach (var div in input.DivisionSchedules)
        {
            assignment.AddDivisionSchedule(new AssignmentDivisionSchedule(
                GuidGenerator.Create(),
                assignment.Id,
                div.DivisionId,
                div.PublishAt,
                div.DueAt,
                CurrentTenant.Id
            ));
        }

        if (input.ChapterIds != null && input.ChapterIds.Count > 0)
            assignment.ChapterIdsJson = System.Text.Json.JsonSerializer.Serialize(input.ChapterIds.Distinct());

        await assignmentRepository.InsertAsync(assignment, autoSave: true);

        var dto = await MapToAssignmentDtoAsync(assignment, academicMediumId);
        return new AssignmentV2CreateResponseDto
        {
            Message = L["ShikshaMitra.Assignment:CreatedSuccessfully"].Value,
            Data = dto,
        };
    }

    // ─────────────────────────────────────────────────────────────────────
    // GET LIST (paginated, filtered by division + publish date)
    // ─────────────────────────────────────────────────────────────────────

    [Authorize(ShikshaMitraSubmodulePermissions.Academics.HomeworkAndAssignment_LearningTasks.View)]
    public async Task<AssignmentV2ListResponseDto> GetListAsync(
        Guid academicMediumId,
        GetAssignmentV2ListFilterDto filter
    )
    {
        var query = await assignmentRepository.WithDetailsAsync(
            a => a.DivisionSchedules,
            a => a.AssignmentType
        );

        var today = Clock.Now.Date;
        var now = Clock.Now;
        var scope = await GetCurrentScopeAsync();
        query = ApplyAssignmentScope(query, scope);

        query = query
            .Where(a => a.EducationMediumId == academicMediumId)
            .Where(a => a.StandardId == filter.StandardId)
            .Where(a => a.SubjectId == filter.SubjectId)
            .Where(a => a.DivisionSchedules.Any(s =>
                s.DivisionId == filter.DivisionId
                && (!filter.AssignmentDate.HasValue ||
                    a.CreationTime.Date == filter.AssignmentDate.Value.Date
                    || (s.PublishDate.HasValue && s.PublishDate.Value.Date == filter.AssignmentDate.Value.Date)
                    || s.DueDate.Date == filter.AssignmentDate.Value.Date)));

        if (!string.IsNullOrWhiteSpace(filter.Search))
        {
            var search = filter.Search.Trim().ToLower();
            query = query.Where(a =>
                a.Title.ToLower().Contains(search) ||
                a.Description.ToLower().Contains(search));
        }

        query = query.OrderByDescending(a => a.CreationTime);

        var totalCount = await asyncExecuter.CountAsync(query);

        var page = filter.Page < 1 ? 1 : filter.Page;
        var pageSize = Math.Clamp(filter.PageSize, 10, 100);
        var totalPages = (int) Math.Ceiling((double) totalCount / pageSize);

        var items = await asyncExecuter.ToListAsync(
            query.Skip((page - 1) * pageSize).Take(pageSize)
        );

        // Batch-load related entities
        var standardIds = items.Select(a => a.StandardId).Distinct().ToList();
        var subjectIds = items.Select(a => a.SubjectId).Distinct().ToList();
        var assignmentTypeIds = items.Select(a => a.AssignmentTypeId).Distinct().ToList();
        var divisionIds = items.SelectMany(a => a.DivisionSchedules.Select(s => s.DivisionId))
            .Distinct().ToList();
        var creatorIds = items.Where(a => a.CreatorId.HasValue)
            .Select(a => a.CreatorId!.Value).Distinct().ToList();
        var updaterIds = items.Where(a => a.LastModifierId.HasValue)
            .Select(a => a.LastModifierId!.Value).Distinct().ToList();

        var allUserIds = creatorIds.Union(updaterIds).Distinct().ToList();

        var standards = await standardRepository.GetListAsync(s => standardIds.Contains(s.Id));
        var subjects = await subjectRepository.GetListAsync(s => subjectIds.Contains(s.Id));
        var assignmentTypes = await assignmentTypeRepository.GetListAsync(t => assignmentTypeIds.Contains(t.Id));
        var divisions = await divisionRepository.GetListAsync(d => divisionIds.Contains(d.Id));
        var users = allUserIds.Any()
            ? await userRepository.GetListAsync(u => allUserIds.Contains(u.Id))
            : new List<IdentityUser>();

        var standardLookup = standards.ToDictionary(s => s.Id, s => s.Name);
        var subjectLookup = subjects.ToDictionary(s => s.Id, s => s.Name);
        var typeLookup = assignmentTypes.ToDictionary(t => t.Id);
        var divisionLookup = divisions.ToDictionary(d => d.Id, d => d.Name);
        var userLookup = users.ToDictionary(u => u.Id, u => $"{u.Name} {u.Surname}".Trim());

        var dtos = items
            .Select(a => MapToAssignmentDto(a, academicMediumId, standardLookup, subjectLookup,
                typeLookup, divisionLookup, userLookup))
            .ToList();

        return new AssignmentV2ListResponseDto
        {
            TotalCount = totalCount,
            CurrentPage = page,
            PageSize = pageSize,
            TotalPages = totalPages,
            Items = dtos,
        };
    }

    // ─────────────────────────────────────────────────────────────────────
    // GET (single)
    // ─────────────────────────────────────────────────────────────────────

    [Authorize(ShikshaMitraSubmodulePermissions.Academics.HomeworkAndAssignment_LearningTasks.View)]
    public async Task<AssignmentV2ResponseDto> GetAsync(Guid id, Guid? academicMediumId = null)
    {
        var q = await assignmentRepository.WithDetailsAsync(
            a => a.DivisionSchedules,
            a => a.AssignmentType
        );

        var assignment = await asyncExecuter.FirstOrDefaultAsync(
            q.Where(a => a.Id == id)
        ) ?? throw new BusinessException("ShikshaMitra.Assignment:NotFound").WithData("Id", id);

        if (academicMediumId.HasValue && assignment.EducationMediumId != academicMediumId.Value)
            throw new BusinessException("ShikshaMitra.Assignment:NotFound").WithData("Id", id);

        await EnsureCurrentUserCanAccessAssignmentAsync(assignment, "get");
        var dto = await MapToAssignmentDtoAsync(assignment, assignment.EducationMediumId ?? Guid.Empty);
        return new AssignmentV2ResponseDto { Data = dto };
    }

    // ─────────────────────────────────────────────────────────────────────
    // UPDATE
    // ─────────────────────────────────────────────────────────────────────

    [Authorize(ShikshaMitraSubmodulePermissions.Academics.HomeworkAndAssignment_LearningTasks.Add)]
    public async Task<AssignmentV2ResponseDto> UpdateAsync(
        Guid assignmentId,
        UpdateAssignmentV2Dto input,
        string? attachmentBlobName
    )
    {
        var q = await assignmentRepository.WithDetailsAsync(a => a.DivisionSchedules);
        var assignment = await asyncExecuter.FirstOrDefaultAsync(q.Where(a => a.Id == assignmentId))
            ?? throw new BusinessException("ShikshaMitra.Assignment:NotFound").WithData("Id", assignmentId);

        await EnsureCurrentUserCanAccessAssignmentAsync(assignment, "update");
        if (assignment.Status != AssignmentStatus.Draft)
            throw new BusinessException("ShikshaMitra.Assignment:CannotUpdatePublished")
                .WithData("AssignmentId", assignmentId);

        var assignmentType = await assignmentManager.ValidateAssignmentTypeAsync(
            input.AssignmentTypeId,
            assignment.EducationMediumId);
        var hierarchy = await ValidateAndResolveHierarchyAsync(
            assignment.EducationMediumId ?? Guid.Empty,
            input);
        await ValidateAssignmentScheduleDatesAsync(
            hierarchy.AcademicYearId,
            input.StandardId,
            input.DivisionSchedules);
        var settings = ResolveEffectiveSettings(input, assignmentType);
        await EnsureCurrentUserCanAccessTargetAsync(
            hierarchy,
            input.StandardId,
            input.DivisionSchedules.Select(schedule => schedule.DivisionId));

        var resolvedBlob = input.RemoveAttachment
            ? null
            : attachmentBlobName != null
                ? AssignmentAttachmentSerializer.Canonicalize(attachmentBlobName)
                : assignment.AttachmentsJson;

        assignment.UpdateBasicInfo(
            input.Title.Trim(),
            input.Description.Trim(),
            settings.TotalMarks,
            resolvedBlob,
            settings.EvaluationRequired,
            settings.EvaluationMethod);
        assignment.AcademicYearId = hierarchy.AcademicYearId;
        assignment.EducationBoardId = hierarchy.BoardId;
        assignment.EducationMediumStageId = hierarchy.MediumStageId;
        assignment.StandardId = input.StandardId;
        assignment.SubjectId = input.SubjectId;
        assignment.AssignmentTypeId = input.AssignmentTypeId;
        assignment.SubmissionType = settings.SubmissionType;
        assignment.ChapterIdsJson = input.ChapterIds != null && input.ChapterIds.Count > 0
            ? System.Text.Json.JsonSerializer.Serialize(input.ChapterIds.Distinct())
            : null;

        // Replace division schedules
        var existing = assignment.DivisionSchedules.ToList();
        await scheduleRepository.DeleteManyAsync(existing);
        assignment.ClearDivisionSchedules();

        foreach (var div in input.DivisionSchedules)
        {
            assignment.AddDivisionSchedule(new AssignmentDivisionSchedule(
                GuidGenerator.Create(),
                assignment.Id,
                div.DivisionId,
                div.PublishAt,
                div.DueAt,
                CurrentTenant.Id
            ));
        }

        await assignmentRepository.UpdateAsync(assignment, autoSave: true);

        var dto = await MapToAssignmentDtoAsync(assignment, assignment.EducationMediumId ?? Guid.Empty);
        return new AssignmentV2ResponseDto { Data = dto };
    }

    // ─────────────────────────────────────────────────────────────────────
    // DELETE
    // ─────────────────────────────────────────────────────────────────────

    [Authorize(ShikshaMitraSubmodulePermissions.Academics.HomeworkAndAssignment_LearningTasks.Delete)]
    public async Task DeleteAsync(Guid assignmentId)
    {
        var q = await assignmentRepository.WithDetailsAsync(a => a.DivisionSchedules);
        var assignment = await asyncExecuter.FirstOrDefaultAsync(q.Where(a => a.Id == assignmentId))
            ?? throw new BusinessException("ShikshaMitra.Assignment:NotFound").WithData("Id", assignmentId);

        await EnsureCurrentUserCanAccessAssignmentAsync(assignment, "delete");
        if (assignment.Status != AssignmentStatus.Draft || assignment.HasPublishedDivisions)
        {
            throw new BusinessException("ShikshaMitra.Assignment:CannotDeletePublished")
                .WithData("AssignmentId", assignmentId)
                .WithData("Status", assignment.Status);
        }

        var submissionsCount = await studentSubmissionRepository.CountAsync(s => s.AssignmentId == assignmentId);
        if (submissionsCount > 0)
        {
            throw new BusinessException(HomeworkAssignmentErrorCodes.AssignmentIsInUse)
                .WithData("message", $"Cannot delete assignment '{assignment.Title}' because it is in use: {submissionsCount} student submission(s). Please remove these submissions first.");
        }

        await assignmentRepository.DeleteAsync(assignment, autoSave: true);
    }

    // ─────────────────────────────────────────────────────────────────────
    // CHANGE STATUS
    // ─────────────────────────────────────────────────────────────────────

    [Authorize(ShikshaMitraSubmodulePermissions.Academics.HomeworkAndAssignment_LearningTasks.Add)]
    [UnitOfWork(true)]
    public async Task<AssignmentStatusUpdateResponseDto> ChangeStatusAsync(
        Guid assignmentId,
        AssignmentStatusUpdateDto input
    )
    {
        var q = await assignmentRepository.WithDetailsAsync(a => a.DivisionSchedules);
        var assignment = await asyncExecuter.FirstOrDefaultAsync(q.Where(a => a.Id == assignmentId))
            ?? throw new BusinessException("ShikshaMitra.Assignment:NotFound").WithData("Id", assignmentId);

        await EnsureCurrentUserCanAccessAssignmentAsync(assignment, "change-status");
        var previousStatus = assignment.Status;
        var newStatus = (AssignmentStatus) input.Status;
        if (newStatus == AssignmentStatus.Published)
        {
            await ValidateExistingAssignmentScheduleDatesAsync(assignment);
        }
        else if (newStatus == AssignmentStatus.Closed)
        {
            await EnsureAssignmentCanCloseAsync(assignment.Id);
        }

        assignment.ChangeStatus(newStatus);

        if (newStatus == AssignmentStatus.Published)
        {
            assignment.PublishAll();
        }

        await assignmentRepository.UpdateAsync(assignment, autoSave: true);

        var updaterName = string.Empty;
        if (CurrentUser.Id.HasValue)
        {
            var user = await userRepository.FindAsync(CurrentUser.Id.Value);
            updaterName = user != null ? $"{user.Name} {user.Surname}".Trim() : string.Empty;
        }

        return new AssignmentStatusUpdateResponseDto
        {
            Id = assignment.Id,
            PreviousStatus = (int) previousStatus,
            CurrentStatus = (int) assignment.Status,
            UpdatedAt = DateTime.UtcNow,
            UpdatedBy = updaterName,
        };
    }

    // ─────────────────────────────────────────────────────────────────────
    // HELPERS
    // ─────────────────────────────────────────────────────────────────────

    [Authorize(ShikshaMitraSubmodulePermissions.Academics.HomeworkAndAssignment_LearningTasks.View)]
    public async Task<LearningTaskDashboardDto> GetDashboardAsync(
        Guid academicMediumId,
        LearningTaskDashboardFilterDto input
    )
    {
        if (academicMediumId == Guid.Empty)
            throw new BusinessException("ShikshaMitra.Assignment:InvalidAcademicMedium");

        var asOfDate = (input.AsOfDate ?? DateTime.UtcNow).Date;
        var query = await assignmentRepository.WithDetailsAsync(a => a.DivisionSchedules);
        query = ApplyAssignmentScope(query, await GetCurrentScopeAsync());
        query = query.Where(a => a.EducationMediumId == academicMediumId);

        if (input.StandardId.HasValue) query = query.Where(a => a.StandardId == input.StandardId.Value);
        if (input.SubjectId.HasValue) query = query.Where(a => a.SubjectId == input.SubjectId.Value);
        if (input.DivisionId.HasValue) query = query.Where(a => a.DivisionSchedules.Any(s => s.DivisionId == input.DivisionId.Value));

        var assignments = await asyncExecuter.ToListAsync(query);
        var rows = await BuildAssignmentDashboardRowsAsync(assignments);

        var dashboard = new LearningTaskDashboardDto
        {
            TotalTasks = rows.Count,
            PendingPublish = rows
                .Where(r => r.Status == (int) AssignmentStatus.Draft || r.PublishedDivisionCount < r.TotalDivisionCount)
                .OrderBy(r => r.NextPublishAt ?? DateTime.MaxValue)
                .Take(20)
                .ToList(),
            DueToday = rows
                .Where(r => r.NextDueAt.HasValue && r.NextDueAt.Value.Date == asOfDate)
                .OrderBy(r => r.NextDueAt)
                .Take(20)
                .ToList(),
            Overdue = rows
                .Where(r => r.NextDueAt.HasValue && r.NextDueAt.Value.Date < asOfDate && r.Status != (int) AssignmentStatus.Closed)
                .OrderBy(r => r.NextDueAt)
                .Take(20)
                .ToList(),
            EvaluationPending = rows
                .Where(r => r.EvaluationPendingCount > 0)
                .OrderByDescending(r => r.EvaluationPendingCount)
                .Take(20)
                .ToList()
        };

        dashboard.PendingPublishCount = rows.Count(r => r.Status == (int) AssignmentStatus.Draft || r.PublishedDivisionCount < r.TotalDivisionCount);
        dashboard.DueTodayCount = rows.Count(r => r.NextDueAt.HasValue && r.NextDueAt.Value.Date == asOfDate);
        dashboard.OverdueCount = rows.Count(r => r.NextDueAt.HasValue && r.NextDueAt.Value.Date < asOfDate && r.Status != (int) AssignmentStatus.Closed);
        dashboard.EvaluationPendingCount = rows.Count(r => r.EvaluationPendingCount > 0);
        return dashboard;
    }

    [Authorize(ShikshaMitraSubmodulePermissions.Academics.HomeworkAndAssignment_LearningTasks.Add)]
    public async Task<LearningTaskReminderResponseDto> SendReminderAsync(
        Guid assignmentId,
        LearningTaskReminderRequestDto input
    )
    {
        var query = await assignmentRepository.WithDetailsAsync(a => a.DivisionSchedules);
        var assignment = await asyncExecuter.FirstOrDefaultAsync(query.Where(a => a.Id == assignmentId))
            ?? throw new BusinessException("ShikshaMitra.Assignment:NotFound").WithData("Id", assignmentId);

        await EnsureCurrentUserCanAccessAssignmentAsync(assignment, "send-reminder");
        var targetSchedules = assignment.DivisionSchedules
            .Where(s => s.IsPublished)
            .Where(s => !input.DivisionId.HasValue || s.DivisionId == input.DivisionId.Value)
            .ToList();
        if (targetSchedules.Count == 0)
        {
            throw new BusinessException("ShikshaMitra.Assignment:ReminderRequiresPublishedDivision")
                .WithData("AssignmentId", assignmentId);
        }

        throw new UserFriendlyException("Open the task submissions and review notification recipients before sending a reminder.")
        {
            Code = "Academic:Notifications:ManualReviewRequired"
        };
    }

    [Authorize(ShikshaMitraSubmodulePermissions.Academics.HomeworkAndAssignment_LearningTasks.View)]
    public async Task<LearningTaskHistoryDto> GetHistoryAsync(Guid assignmentId)
    {
        var query = await assignmentRepository.WithDetailsAsync(a => a.DivisionSchedules);
        var assignment = await asyncExecuter.FirstOrDefaultAsync(query.Where(a => a.Id == assignmentId))
            ?? throw new BusinessException("ShikshaMitra.Assignment:NotFound").WithData("Id", assignmentId);

        await EnsureCurrentUserCanAccessAssignmentAsync(assignment, "get-history");
        var items = new List<LearningTaskHistoryItemDto>
        {
            new()
            {
                Action = "Created",
                Summary = $"Assignment created in {assignment.Status} status.",
                OccurredAt = assignment.CreationTime,
                ActorUserId = assignment.CreatorId,
                Severity = "info"
            }
        };

        if (assignment.DivisionSchedules.Any(s => s.PublishedAt.HasValue))
        {
            items.Add(new()
            {
                Action = "Published",
                Summary = $"{assignment.DivisionSchedules.Count(s => s.IsPublished)} division schedule(s) published.",
                OccurredAt = assignment.DivisionSchedules.Where(s => s.PublishedAt.HasValue).Min(s => s.PublishedAt!.Value),
                ActorUserId = assignment.LastModifierId ?? assignment.CreatorId,
                Severity = "success"
            });
        }

        if (assignment.LastModificationTime.HasValue)
        {
            items.Add(new()
            {
                Action = "Updated",
                Summary = $"Assignment last updated while status was {assignment.Status}.",
                OccurredAt = assignment.LastModificationTime.Value,
                ActorUserId = assignment.LastModifierId,
                Severity = "info"
            });
        }

        if (assignment.Status == AssignmentStatus.Closed)
        {
            items.Add(new()
            {
                Action = "Closed",
                Summary = "Assignment closed after pending-submission validation.",
                OccurredAt = assignment.LastModificationTime ?? DateTimeOffset.UtcNow,
                ActorUserId = assignment.LastModifierId,
                Severity = "success"
            });
        }

        return new LearningTaskHistoryDto
        {
            TaskId = assignment.Id,
            TaskType = "assignment",
            Items = items.OrderByDescending(i => i.OccurredAt).ToList()
        };
    }
}
