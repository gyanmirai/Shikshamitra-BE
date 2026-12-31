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

[Authorize]
[RemoteService(IsEnabled = false)]
public partial class HomeworkAppService(
    IRepository<HomeworkAssignmentEntity, Guid> homeworkRepository,
    IRepository<HomeworkDivisionSchedule, Guid> scheduleRepository,
    IDivisionRepository divisionRepository,
    IRepository<Standard, Guid> standardRepository,
    IRepository<Subject, Guid> subjectRepository,
    IRepository<AssignedSubject, Guid> assignedSubjectRepository,
    IRepository<TeacherSubjectAllocation, Guid> teacherSubjectAllocationRepository,
    IRepository<AssignedSubjectChapter, Guid> chapterRepository,
    IHomeworkTypeRepository homeworkTypeRepository,
    IRepository<IdentityUser, Guid> userRepository,
    IUserScopeAccessService userScopeAccessService,
    HomeworkManager homeworkManager,
    IAsyncQueryableExecuter asyncExecuter,
    IRepository<StudentSubmissionEntity, Guid> studentSubmissionRepository,
    IRepository<AcademicCalendar, Guid> calendarRepository,
    IRepository<AcademicCalendarDay, Guid> calendarDayRepository,
    IRepository<Employee, Guid> employeeRepository,
    IReportingManagerAccessService reportingManagerAccessService,
    AcademicHierarchyQueryScope hierarchyScope,
    HomeworkPublicationEventCapture publicationEvents,
    LearningTaskEnrollmentEligibility eligibility
) : ApplicationService, IHomeworkAppService
{


    // ─────────────────────────────────────────────────────────────────────
    // CREATE
    // ─────────────────────────────────────────────────────────────────────

    [Authorize(ShikshaMitraSubmodulePermissions.Academics.HomeworkAndAssignment_LearningTasks.Add)]
    public async Task<HomeworkCreateResponseDto> CreateAsync(
        Guid academicMediumId,
        CreateHomeworkDto input,
        string? attachmentBlobName
    )
    {
        if (academicMediumId == Guid.Empty)
            throw new BusinessException("ShikshaMitra.Homework:InvalidAcademicMedium");

        await EnsureCurrentUserCanAccessTargetAsync(
            academicMediumId,
            input.StandardId,
            input.SubjectId,
            input.DivisionSchedules.Select(schedule => schedule.DivisionId));

        await homeworkManager.ValidateHomeworkTypeAsync(input.HomeworkTypeId);
        await ValidateHomeworkScheduleDatesAsync(academicMediumId, input.StandardId, input.DivisionSchedules);
        var academicScope = await GetHomeworkAcademicScopeAsync(academicMediumId, input.StandardId);

        var divisionData = input.DivisionSchedules
            .Select(d => (d.DivisionId, d.PublishAt, d.DueAt))
            .ToList();

        var homework = new HomeworkAssignmentEntity(
            GuidGenerator.Create(),
            input.StandardId,
            input.SubjectId,
            input.Title,
            input.Description,
            input.HomeworkTypeId,
            (SubmissionType) input.SubmissionType,
            CurrentTenant.Id,
            academicYearId: academicScope.AcademicYearId,
            chapterIdsJson: null,
            attachmentsJson: null,
            educationBoardId: academicScope.EducationBoardId,
            educationMediumId: academicMediumId,
            educationMediumStageId: academicScope.EducationMediumStageId
        );

        // Store chapter IDs in JSON and single chapterId for backward compatibility
        if (input.ChapterIds != null && input.ChapterIds.Any())
        {
            homework.ChapterIdsJson = System.Text.Json.JsonSerializer.Serialize(input.ChapterIds);
            homework.ChapterId = input.ChapterIds.First();
        }
        else
        {
            homework.ChapterId = input.ChapterId;
            if (input.ChapterId.HasValue && input.ChapterId.Value != Guid.Empty)
            {
                homework.ChapterIdsJson = System.Text.Json.JsonSerializer.Serialize(new List<Guid> { input.ChapterId.Value });
            }
        }
        homework.DocumentUrl = attachmentBlobName;

        foreach (var div in input.DivisionSchedules)
        {
            homework.AddDivisionSchedule(new HomeworkDivisionSchedule(
                GuidGenerator.Create(),
                homework.Id,
                div.DivisionId,
                div.PublishAt,
                div.DueAt,
                CurrentTenant.Id
            ));
        }

        await homeworkRepository.InsertAsync(homework, autoSave: true);

        var dto = await MapToHomeworkDtoAsync(homework, academicMediumId);
        return new HomeworkCreateResponseDto
        {
            Message = L["ShikshaMitra.Homework:CreatedSuccessfully"].Value,
            Data = dto,
        };
    }

    // ─────────────────────────────────────────────────────────────────────
    // GET LIST (paginated, filtered by division + publish date)
    // ─────────────────────────────────────────────────────────────────────

    [Authorize(ShikshaMitraSubmodulePermissions.Academics.HomeworkAndAssignment_LearningTasks.View)]
    public async Task<HomeworkListResponseDto> GetListAsync(
        Guid academicMediumId,
        GetHomeworkListFilterDto filter
    )
    {
        var query = await homeworkRepository.WithDetailsAsync(
            h => h.DivisionSchedules,
            h => h.HomeworkType!
        );

        query = query
            .Where(h => h.EducationMediumId == academicMediumId)
            .Where(h => h.StandardId == filter.StandardId)
            .Where(h => h.SubjectId == filter.SubjectId);
        query = await ApplyCurrentUserScopeAsync(query);

        if (filter.HomeworkDate.HasValue)
        {
            var homeworkDate = filter.HomeworkDate.Value.Date;
            query = query.Where(h => h.DivisionSchedules.Any(s =>
                s.DivisionId == filter.DivisionId
                && (
                    h.CreationTime.Date == homeworkDate
                    || (s.PublishDate.HasValue && s.PublishDate.Value.Date == homeworkDate)
                    || s.DueDate.Date == homeworkDate
                )));
        }
        else
        {
            query = query.Where(h => h.DivisionSchedules.Any(s =>
                s.DivisionId == filter.DivisionId));
        }

        if (!string.IsNullOrWhiteSpace(filter.Search))
        {
            var search = filter.Search.Trim().ToLower();
            query = query.Where(h =>
                h.Title.ToLower().Contains(search) ||
                h.Description.ToLower().Contains(search));
        }

        query = query.OrderByDescending(h => h.CreationTime);

        var totalCount = await asyncExecuter.CountAsync(query);

        var page = filter.Page < 1 ? 1 : filter.Page;
        var pageSize = Math.Clamp(filter.PageSize, 10, 100);
        var totalPages = (int) Math.Ceiling((double) totalCount / pageSize);

        var items = await asyncExecuter.ToListAsync(
            query.Skip((page - 1) * pageSize).Take(pageSize)
        );

        // Batch-load related entities to avoid N+1
        var standardIds = items.Select(h => h.StandardId).Distinct().ToList();
        var subjectIds = items.Select(h => h.SubjectId).Distinct().ToList();
        var chapterIds = new List<Guid>();
        foreach (var h in items)
        {
            if (!string.IsNullOrWhiteSpace(h.ChapterIdsJson))
            {
                try
                {
                    var ids = System.Text.Json.JsonSerializer.Deserialize<List<Guid>>(h.ChapterIdsJson);
                    if (ids != null) chapterIds.AddRange(ids);
                }
                catch { /* ignore invalid json */ }
            }
            else if (h.ChapterId.HasValue)
            {
                chapterIds.Add(h.ChapterId.Value);
            }
        }
        chapterIds = chapterIds.Distinct().ToList();
        var homeworkTypeIds = items.Where(h => h.HomeworkTypeId.HasValue)
            .Select(h => h.HomeworkTypeId!.Value).Distinct().ToList();
        var divisionIds = items.SelectMany(h => h.DivisionSchedules.Select(s => s.DivisionId))
            .Distinct().ToList();
        var creatorIds = items.Where(h => h.CreatorId.HasValue)
            .Select(h => h.CreatorId!.Value).Distinct().ToList();
        var updaterIds = items.Where(h => h.LastModifierId.HasValue)
            .Select(h => h.LastModifierId!.Value).Distinct().ToList();

        var allUserIds = creatorIds.Union(updaterIds).Distinct().ToList();

        var standards = await standardRepository.GetListAsync(s => standardIds.Contains(s.Id));
        // Build subjectLookup keyed by h.SubjectId (may be Subject.Id or AssignedSubject.Id)
        var directSubjects = await subjectRepository.GetListAsync(s => subjectIds.Contains(s.Id));
        var subjectLookupByHomeworkId = directSubjects.ToDictionary(s => s.Id, s => s.Name);
        var missingSubjectIds = subjectIds.Where(id => !subjectLookupByHomeworkId.ContainsKey(id)).ToList();
        if (missingSubjectIds.Count > 0)
        {
            // Fallback: some SubjectIds might actually be AssignedSubject.Id values
            var fallbackAssigned = await assignedSubjectRepository.GetListAsync(a => missingSubjectIds.Contains(a.Id));
            if (fallbackAssigned.Count > 0)
            {
                var resolvedSubjectIds = fallbackAssigned.Select(a => a.SubjectId).Distinct().ToList();
                var resolvedSubjects = await subjectRepository.GetListAsync(s => resolvedSubjectIds.Contains(s.Id));
                var resolvedBySubjectId = resolvedSubjects.ToDictionary(s => s.Id, s => s.Name);
                foreach (var a in fallbackAssigned)
                    if (resolvedBySubjectId.TryGetValue(a.SubjectId, out var resolvedName))
                        subjectLookupByHomeworkId[a.Id] = resolvedName; // key = AssignedSubject.Id
            }
        }
        var chapters = chapterIds.Any()
            ? await chapterRepository.GetListAsync(c => chapterIds.Contains(c.Id))
            : new List<AssignedSubjectChapter>();
        var hwTypes = homeworkTypeIds.Any()
            ? await homeworkTypeRepository.GetListAsync(t => homeworkTypeIds.Contains(t.Id))
            : new List<HomeworkType>();
        var divisions = await divisionRepository.GetListAsync(d => divisionIds.Contains(d.Id));
        var users = allUserIds.Any()
            ? await userRepository.GetListAsync(u => allUserIds.Contains(u.Id))
            : new List<IdentityUser>();
        var homeworkIds = items.Select(h => h.Id).ToList();
        var submissionLookup = await GetHomeworkSubmissionSummariesAsync(homeworkIds);

        var standardLookup = standards.ToDictionary(s => s.Id, s => s.Name);
        var subjectLookup = subjectLookupByHomeworkId;
        var chapterLookup = chapters.ToDictionary(c => c.Id, c => c.ChapterName);
        var hwTypeLookup = hwTypes.ToDictionary(t => t.Id);
        var divisionLookup = divisions.ToDictionary(d => d.Id, d => d.Name);
        var userLookup = users.ToDictionary(u => u.Id, GetUserDisplayName);

        var dtos = items
            .Select(h => MapToHomeworkDto(h, academicMediumId, standardLookup, subjectLookup,
                chapterLookup, hwTypeLookup, divisionLookup, userLookup,
                submissionLookup.GetValueOrDefault(h.Id)))
            .ToList();

        return new HomeworkListResponseDto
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
    public async Task<HomeworkResponseDto> GetAsync(Guid homeworkId, Guid? academicMediumId = null)
    {
        var q = await homeworkRepository.WithDetailsAsync(
            h => h.DivisionSchedules,
            h => h.HomeworkType!
        );

        var homework = await asyncExecuter.FirstOrDefaultAsync(
            q.Where(h => h.Id == homeworkId)
        ) ?? throw new BusinessException("ShikshaMitra.Homework:NotFound").WithData("Id", homeworkId);

        if (academicMediumId.HasValue && homework.EducationMediumId != academicMediumId.Value)
            throw new BusinessException("ShikshaMitra.Homework:NotFound").WithData("Id", homeworkId);

        await EnsureCurrentUserCanAccessHomeworkAsync(homework, nameof(GetAsync));

        var dto = await MapToHomeworkDtoAsync(homework, homework.EducationMediumId ?? Guid.Empty);
        return new HomeworkResponseDto { Data = dto };
    }

    // ─────────────────────────────────────────────────────────────────────
    // UPDATE
    // ─────────────────────────────────────────────────────────────────────

    [Authorize(ShikshaMitraSubmodulePermissions.Academics.HomeworkAndAssignment_LearningTasks.Add)]
    public async Task<HomeworkResponseDto> UpdateAsync(
        Guid homeworkId,
        UpdateHomeworkDto input,
        string? attachmentBlobName
    )
    {
        var q = await homeworkRepository.WithDetailsAsync(h => h.DivisionSchedules);
        var homework = await asyncExecuter.FirstOrDefaultAsync(q.Where(h => h.Id == homeworkId))
            ?? throw new BusinessException("ShikshaMitra.Homework:NotFound").WithData("Id", homeworkId);

        await EnsureCurrentUserCanAccessHomeworkAsync(homework, nameof(UpdateAsync));
        await EnsureCurrentUserCanAccessTargetAsync(
            homework.EducationMediumId ?? Guid.Empty,
            input.StandardId,
            input.SubjectId,
            input.DivisionSchedules.Select(schedule => schedule.DivisionId));

        if (homework.Status != HomeworkStatus.Draft)
            throw new BusinessException("ShikshaMitra.Homework:CannotUpdatePublished")
                .WithData("HomeworkId", homeworkId);

        await homeworkManager.ValidateHomeworkTypeAsync(input.HomeworkTypeId);
        var academicScope = await GetHomeworkAcademicScopeAsync(homework.EducationMediumId, input.StandardId);
        await ValidateHomeworkScheduleDatesAsync(academicScope.EducationMediumId, input.StandardId, input.DivisionSchedules);

        // Keep existing blob if no new one provided
        var resolvedBlob = attachmentBlobName ?? homework.DocumentUrl;

        string? chapterIdsJson = null;
        Guid? firstChapterId = null;

        if (input.ChapterIds != null && input.ChapterIds.Any())
        {
            chapterIdsJson = System.Text.Json.JsonSerializer.Serialize(input.ChapterIds);
            firstChapterId = input.ChapterIds.First();
        }
        else
        {
            firstChapterId = input.ChapterId;
            if (input.ChapterId.HasValue && input.ChapterId.Value != Guid.Empty)
            {
                chapterIdsJson = System.Text.Json.JsonSerializer.Serialize(new List<Guid> { input.ChapterId.Value });
            }
        }

        homework.UpdateBasicInfo(input.Title, input.Description, chapterIdsJson, homework.AttachmentsJson);
        homework.ChapterId = firstChapterId;
        homework.SubjectId = input.SubjectId;
        homework.StandardId = input.StandardId;
        homework.AcademicYearId = academicScope.AcademicYearId;
        homework.EducationBoardId = academicScope.EducationBoardId;
        homework.EducationMediumId = academicScope.EducationMediumId;
        homework.EducationMediumStageId = academicScope.EducationMediumStageId;
        homework.HomeworkTypeId = input.HomeworkTypeId;
        homework.SubmissionType = (SubmissionType) input.SubmissionType;
        homework.DocumentUrl = resolvedBlob;

        // Replace division schedules
        var existing = homework.DivisionSchedules.ToList();
        await scheduleRepository.DeleteManyAsync(existing);
        homework.ClearDivisionSchedules();

        foreach (var div in input.DivisionSchedules)
        {
            homework.AddDivisionSchedule(new HomeworkDivisionSchedule(
                GuidGenerator.Create(),
                homework.Id,
                div.DivisionId,
                div.PublishAt,
                div.DueAt,
                CurrentTenant.Id
            ));
        }

        await homeworkRepository.UpdateAsync(homework, autoSave: true);

        var dto = await MapToHomeworkDtoAsync(homework, homework.EducationMediumId ?? Guid.Empty);
        return new HomeworkResponseDto { Data = dto };
    }

    // ─────────────────────────────────────────────────────────────────────
    // DELETE
    // ─────────────────────────────────────────────────────────────────────

    [Authorize(ShikshaMitraSubmodulePermissions.Academics.HomeworkAndAssignment_LearningTasks.Delete)]
    public async Task DeleteAsync(Guid homeworkId)
    {
        var q = await homeworkRepository.WithDetailsAsync(h => h.DivisionSchedules);
        var homework = await asyncExecuter.FirstOrDefaultAsync(q.Where(h => h.Id == homeworkId))
            ?? throw new BusinessException("ShikshaMitra.Homework:NotFound").WithData("Id", homeworkId);

        await EnsureCurrentUserCanAccessHomeworkAsync(homework, nameof(DeleteAsync));

        if (homework.Status != HomeworkStatus.Draft || homework.IsPublished || homework.HasPublishedDivisions)
        {
            throw new BusinessException("ShikshaMitra.Homework:CannotDeletePublished")
                .WithData("HomeworkId", homeworkId)
                .WithData("Status", homework.Status);
        }

        var submissionsCount = await studentSubmissionRepository.CountAsync(s => s.HomeworkAssignmentId == homeworkId);
        if (submissionsCount > 0)
        {
            throw new BusinessException(HomeworkAssignmentErrorCodes.HomeworkIsInUse)
                .WithData("message", $"Cannot delete homework '{homework.Title}' because it is in use: {submissionsCount} student submission(s). Please remove these submissions first.");
        }

        await homeworkRepository.DeleteAsync(homework, autoSave: true);
    }

    // ─────────────────────────────────────────────────────────────────────
    // CHANGE STATUS
    // ─────────────────────────────────────────────────────────────────────

    [Authorize(ShikshaMitraSubmodulePermissions.Academics.HomeworkAndAssignment_LearningTasks.Add)]
    [UnitOfWork(true)]
    public virtual async Task<HomeworkStatusUpdateResponseDto> ChangeStatusAsync(
        Guid homeworkId,
        HomeworkStatusUpdateDto input
    )
    {
        var q = await homeworkRepository.WithDetailsAsync(h => h.DivisionSchedules);
        var homework = await asyncExecuter.FirstOrDefaultAsync(q.Where(h => h.Id == homeworkId))
            ?? throw new BusinessException("ShikshaMitra.Homework:NotFound").WithData("Id", homeworkId);

        await EnsureCurrentUserCanAccessHomeworkAsync(homework, nameof(ChangeStatusAsync));

        var previousStatus = homework.Status;
        var newStatus = (HomeworkStatus)input.Status;
        if (newStatus == HomeworkStatus.Published)
        {
            await ValidateExistingHomeworkScheduleDatesAsync(homework);
        }
        else if (newStatus == HomeworkStatus.Closed)
        {
            await EnsureHomeworkCanCloseAsync(homework.Id);
        }

        homework.ChangeStatus(newStatus);

        if (newStatus == HomeworkStatus.Published)
        {
            homework.PublishAll();
        }

        await homeworkRepository.UpdateAsync(homework, autoSave: true);
        if (newStatus == HomeworkStatus.Published)
        {
            await publicationEvents.CaptureAsync(homework, CurrentUser.Id);
        }

        var updaterName = string.Empty;
        if (CurrentUser.Id.HasValue)
        {
            var user = await userRepository.FindAsync(CurrentUser.Id.Value);
            updaterName = user != null ? $"{user.Name} {user.Surname}".Trim() : string.Empty;
        }

        return new HomeworkStatusUpdateResponseDto
        {
            Id = homework.Id,
            PreviousStatus = (int) previousStatus,
            CurrentStatus = (int) homework.Status,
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
            throw new BusinessException("ShikshaMitra.Homework:InvalidAcademicMedium");

        var asOfDate = (input.AsOfDate ?? DateTime.UtcNow).Date;
        var query = await homeworkRepository.WithDetailsAsync(h => h.DivisionSchedules);
        query = query.Where(h => h.EducationMediumId == academicMediumId);
        query = await ApplyCurrentUserScopeAsync(query);

        if (input.StandardId.HasValue) query = query.Where(h => h.StandardId == input.StandardId.Value);
        if (input.SubjectId.HasValue) query = query.Where(h => h.SubjectId == input.SubjectId.Value);
        if (input.DivisionId.HasValue) query = query.Where(h => h.DivisionSchedules.Any(s => s.DivisionId == input.DivisionId.Value));

        var homeworks = await asyncExecuter.ToListAsync(query);
        var rows = await BuildHomeworkDashboardRowsAsync(homeworks);

        var dashboard = new LearningTaskDashboardDto
        {
            TotalTasks = rows.Count,
            PendingPublish = rows
                .Where(r => r.Status == (int)HomeworkStatus.Draft || r.PublishedDivisionCount < r.TotalDivisionCount)
                .OrderBy(r => r.NextPublishAt ?? DateTime.MaxValue)
                .Take(20)
                .ToList(),
            DueToday = rows
                .Where(r => r.NextDueAt.HasValue && r.NextDueAt.Value.Date == asOfDate)
                .OrderBy(r => r.NextDueAt)
                .Take(20)
                .ToList(),
            Overdue = rows
                .Where(r => r.NextDueAt.HasValue && r.NextDueAt.Value.Date < asOfDate && r.Status != (int)HomeworkStatus.Closed)
                .OrderBy(r => r.NextDueAt)
                .Take(20)
                .ToList(),
            EvaluationPending = rows
                .Where(r => r.EvaluationPendingCount > 0)
                .OrderByDescending(r => r.EvaluationPendingCount)
                .Take(20)
                .ToList()
        };

        dashboard.PendingPublishCount = rows.Count(r => r.Status == (int)HomeworkStatus.Draft || r.PublishedDivisionCount < r.TotalDivisionCount);
        dashboard.DueTodayCount = rows.Count(r => r.NextDueAt.HasValue && r.NextDueAt.Value.Date == asOfDate);
        dashboard.OverdueCount = rows.Count(r => r.NextDueAt.HasValue && r.NextDueAt.Value.Date < asOfDate && r.Status != (int)HomeworkStatus.Closed);
        dashboard.EvaluationPendingCount = rows.Count(r => r.EvaluationPendingCount > 0);
        return dashboard;
    }

    [Authorize(ShikshaMitraSubmodulePermissions.Academics.HomeworkAndAssignment_LearningTasks.Add)]
    public async Task<LearningTaskReminderResponseDto> SendReminderAsync(
        Guid homeworkId,
        LearningTaskReminderRequestDto input
    )
    {
        var query = await homeworkRepository.WithDetailsAsync(h => h.DivisionSchedules);
        var homework = await asyncExecuter.FirstOrDefaultAsync(query.Where(h => h.Id == homeworkId))
            ?? throw new BusinessException("ShikshaMitra.Homework:NotFound").WithData("Id", homeworkId);

        await EnsureCurrentUserCanAccessHomeworkAsync(homework, nameof(SendReminderAsync));

        var targetSchedules = homework.DivisionSchedules
            .Where(s => s.IsPublished)
            .Where(s => !input.DivisionId.HasValue || s.DivisionId == input.DivisionId.Value)
            .ToList();
        if (targetSchedules.Count == 0)
        {
            throw new BusinessException("ShikshaMitra.Homework:ReminderRequiresPublishedDivision")
                .WithData("HomeworkId", homeworkId);
        }

        throw new UserFriendlyException("Open the task submissions and review notification recipients before sending a reminder.")
        {
            Code = "Academic:Notifications:ManualReviewRequired"
        };
    }

    [Authorize(ShikshaMitraSubmodulePermissions.Academics.HomeworkAndAssignment_LearningTasks.View)]
    public async Task<LearningTaskHistoryDto> GetHistoryAsync(Guid homeworkId)
    {
        var query = await homeworkRepository.WithDetailsAsync(h => h.DivisionSchedules);
        var homework = await asyncExecuter.FirstOrDefaultAsync(query.Where(h => h.Id == homeworkId))
            ?? throw new BusinessException("ShikshaMitra.Homework:NotFound").WithData("Id", homeworkId);

        await EnsureCurrentUserCanAccessHomeworkAsync(homework, nameof(GetHistoryAsync));

        var items = new List<LearningTaskHistoryItemDto>
        {
            new()
            {
                Action = "Created",
                Summary = $"Homework created in {homework.Status} status.",
                OccurredAt = homework.CreationTime,
                ActorUserId = homework.CreatorId,
                Severity = "info"
            }
        };

        if (homework.DivisionSchedules.Any(s => s.PublishedAt.HasValue))
        {
            items.Add(new()
            {
                Action = "Published",
                Summary = $"{homework.DivisionSchedules.Count(s => s.IsPublished)} division schedule(s) published.",
                OccurredAt = homework.DivisionSchedules.Where(s => s.PublishedAt.HasValue).Min(s => s.PublishedAt!.Value),
                ActorUserId = homework.LastModifierId ?? homework.CreatorId,
                Severity = "success"
            });
        }

        if (homework.LastModificationTime.HasValue)
        {
            items.Add(new()
            {
                Action = "Updated",
                Summary = $"Homework last updated while status was {homework.Status}.",
                OccurredAt = homework.LastModificationTime.Value,
                ActorUserId = homework.LastModifierId,
                Severity = "info"
            });
        }

        if (homework.Status == HomeworkStatus.Closed)
        {
            items.Add(new()
            {
                Action = "Closed",
                Summary = "Homework closed after pending-submission validation.",
                OccurredAt = homework.LastModificationTime ?? DateTimeOffset.UtcNow,
                ActorUserId = homework.LastModifierId,
                Severity = "success"
            });
        }

        return new LearningTaskHistoryDto
        {
            TaskId = homework.Id,
            TaskType = "homework",
            Items = items.OrderByDescending(i => i.OccurredAt).ToList()
        };
    }
}
