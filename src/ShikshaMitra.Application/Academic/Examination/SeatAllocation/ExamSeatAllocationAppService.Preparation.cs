using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Academic.Examination.Exams;
using ShikshaMitra.Academic.Curriculum;
using ShikshaMitra.Academic.Examination.SeatAllocation.Dtos;
using ShikshaMitra.Academic.Examination.Settings;
using ShikshaMitra.Academic.Curriculum.Settings;
using ShikshaMitra.Common.Excel;
using ShikshaMitra.Common.Excel.Elements;
using ShikshaMitra.Common.PDF;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Students;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.TenantSettings.RoomsManagement.Rooms;
using ShikshaMitra.TenantSettings.RoomsManagement.Rooms.Services;
using ShikshaMitra.TenantSettings.Standards;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.Data;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Guids;
using Volo.Abp.Uow;

namespace ShikshaMitra.Academic.Examination.SeatAllocation;

public partial class ExamSeatAllocationAppService
{
    [UnitOfWork]
    public async Task<SeatingPlanWorkspaceDto> PrepareSeatingPlanAsync(
        Guid examId,
        PrepareSeatingPlanInputDto input)
    {
        return await PrepareSeatingPlanCoreAsync(examId, input.Name, input.ExamSubjectIds);
    }

    /// <summary>
    /// Compatibility entry point for the former session-first client. The subject
    /// selection is intentionally no longer expanded to the complete time slot.
    /// </summary>
    [UnitOfWork]
    public async Task<SeatingPlanWorkspaceDto> PrepareSessionSeatingPlanAsync(
        Guid examId,
        PrepareSessionSeatingPlanInputDto input)
    {
        var workspace = await PrepareSeatingPlanCoreAsync(examId, input.Name, input.ExamSubjectIds);
        var exam = await GetScopedExamAsync(examId);
        var selectedSubjects = exam.ExamSubjects
            .Where(subject => input.ExamSubjectIds.Contains(subject.Id))
            .ToList();
        var sessionKeys = selectedSubjects.Select(ExamSeatingSchedule.BuildSessionKey).Distinct().ToList();
        if (workspace.SelectedSeatingPlanId.HasValue && sessionKeys.Count == 1 &&
            !sessionKeys[0].StartsWith("unscheduled:", StringComparison.Ordinal))
        {
            var plan = await seatingPlanRepository.GetAsync(workspace.SelectedSeatingPlanId.Value);
            if (string.IsNullOrWhiteSpace(plan.SessionKey))
            {
                plan.AssignSessionKey(sessionKeys[0]);
                await seatingPlanRepository.UpdateAsync(plan, autoSave: true);
            }
            return await GetSeatingPlanWorkspaceAsync(examId, plan.Id);
        }

        return workspace;
    }

    private async Task<SeatingPlanWorkspaceDto> PrepareSeatingPlanCoreAsync(
        Guid examId,
        string? requestedName,
        IReadOnlyCollection<Guid> requestedExamSubjectIds)
    {
        var exam = await GetScopedExamAsync(examId);
        await ThrowIfExaminationSeatingPublishedAsync(examId);
        var requestedIds = requestedExamSubjectIds.Distinct().ToHashSet();
        var requestedSubjects = exam.ExamSubjects.Where(subject => requestedIds.Contains(subject.Id)).ToList();
        if (requestedSubjects.Count != requestedIds.Count)
            throw new UserFriendlyException("One or more selected subjects do not belong to this exam.");
        if (requestedSubjects.Count == 0)
            throw new UserFriendlyException("Select at least one subject for the seating plan.");
        if (requestedSubjects.Any(subject =>
            !subject.ExamDate.HasValue || !subject.StartTime.HasValue || !subject.EndTime.HasValue))
            throw new UserFriendlyException("Complete the examination date and time for every selected subject before preparing seating.");

        var plans = await seatingPlanRepository.GetListAsync(plan => plan.ExamId == examId);
        var planIds = plans.Select(plan => plan.Id).ToHashSet();
        var planSubjects = planIds.Count == 0
            ? []
            : await seatingPlanSubjectRepository.GetListAsync(subject =>
                subject.ExamId == examId && planIds.Contains(subject.SeatingPlanId));
        var subjectIdsByPlan = planSubjects
            .GroupBy(subject => subject.SeatingPlanId)
            .ToDictionary(
                group => group.Key,
                group => group.Select(subject => subject.ExamSubjectId).ToHashSet());

        var existing = plans.FirstOrDefault(plan =>
            subjectIdsByPlan.TryGetValue(plan.Id, out var ids) && ids.SetEquals(requestedIds));
        if (existing != null)
            return await GetSeatingPlanWorkspaceAsync(examId, existing.Id);

        var scopeType = requestedIds.Count == 1
            ? SeatingPlanScopeType.SingleSubject
            : SeatingPlanScopeType.SelectedSubjects;
        await EnsureSubjectWiseSubjectsAreAvailableAsync(examId, null, scopeType, requestedIds);

        var subjectDtos = await GetExamSubjectDtosAsync(exam);
        var selectedSubjectNames = subjectDtos
            .Where(subject => requestedIds.Contains(subject.ExamSubjectId))
            .Select(subject => subject.SubjectName)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .ToList();
        var defaultName = selectedSubjectNames.Count == 1
            ? selectedSubjectNames[0]
            : $"{selectedSubjectNames.Count} subjects · Shared plan";
        var planName = string.IsNullOrWhiteSpace(requestedName) ? defaultName : requestedName.Trim();
        if (planName.Length > 128)
            throw new UserFriendlyException("The seating plan name cannot exceed 128 characters.");

        var plan = new ExamSeatingPlan(
            guidGenerator.Create(),
            CurrentTenant.Id,
            exam.Id,
            planName,
            scopeType);
        await seatingPlanRepository.InsertAsync(plan, autoSave: true);
        await EnsurePlanSubjectsAsync(exam, plan, requestedIds.ToList());
        await auditLogRepository.InsertAsync(new SeatingPlanAuditLog(
            guidGenerator.Create(),
            CurrentTenant.Id,
            examId,
            plan.Id,
            SeatingPlanAuditAction.SavedDraft,
            CurrentUser.Id ?? Guid.Empty,
            CurrentUser.Name,
            requestedIds.Count == 1
                ? "Prepared an individual-subject examination seating plan."
                : $"Prepared a shared examination seating plan for {requestedIds.Count} subjects.",
            null), autoSave: true);

        return await GetSeatingPlanWorkspaceAsync(examId, plan.Id);
    }

    private async Task<ExaminationSeatingReadinessDto> BuildExaminationSeatingReadinessAsync(Exam exam, SeatingReadContext? context = null)
    {
        var publication = await FindSeatingPublicationAsync(exam.Id);
        context ??= await LoadSeatingReadContextAsync(exam);
        var plans = context.Plans;
        var planIds = plans.Select(plan => plan.Id).ToHashSet();
        var planSubjects = context.Subjects.Where(subject => planIds.Contains(subject.SeatingPlanId)).ToList();
        var subjectDtos = await GetExamSubjectDtosAsync(exam);
        return await BuildExaminationSeatingReadinessAsync(
            exam, publication, plans, planSubjects, subjectDtos, context: context);
    }

    private async Task<ExaminationSeatingReadinessDto> BuildExaminationSeatingReadinessAsync(
        Exam exam,
        ExamSeatingPublication? publication,
        IReadOnlyList<ExamSeatingPlan> plans,
        IReadOnlyList<ExamSeatingPlanSubject> planSubjects,
        IReadOnlyList<SeatingPlanSubjectDto> subjectDtos,
        IReadOnlyDictionary<Guid, (int total, int allocated)>? planCounts = null,
        SeatingReadContext? context = null)
    {
        context ??= await LoadSeatingReadContextAsync(exam, plans, planSubjects);
        var subjectNamesById = subjectDtos.ToDictionary(subject => subject.ExamSubjectId, subject => subject.SubjectName);
        var readiness = new ExaminationSeatingReadinessDto
        {
            ExamId = exam.Id,
            IsPublished = publication != null,
            CanResetDraft = publication == null && plans.Count > 0,
            TotalSubjectCount = exam.ExamSubjects.Count,
            PlannedSubjectCount = planSubjects.Select(subject => subject.ExamSubjectId).Distinct().Count(),
            TotalPlanCount = plans.Count,
            PublishedAt = publication?.PublishedAt,
            PublishedByUserId = publication?.PublishedByUserId,
            PublicationVersion = publication?.ConcurrencyStamp
        };

        foreach (var plan in plans)
        {
            var (total, allocated) = planCounts != null
                ? planCounts[plan.Id]
                : (GetEligibleStudentIds(exam, plan, context).Count, context.Allocations.Count(allocation => allocation.SeatingPlanId == plan.Id));
            readiness.TotalStudentSeats += total;
            readiness.AllocatedStudentSeats += allocated;
        }

        if (publication != null)
        {
            readiness.ReadyPlanCount = plans.Count;
            readiness.IsReadyToPublish = true;
            return readiness;
        }

        if (exam.ExamSubjects.Count == 0)
        {
            readiness.Blockers.Add(new ExaminationSeatingIssueDto
            {
                Code = "NO_EXAM_SUBJECTS",
                Message = "Add at least one scheduled subject before preparing examination seating."
            });
        }

        if (plans.Count == 0)
        {
            readiness.Blockers.Add(new ExaminationSeatingIssueDto
            {
                Code = "NO_SEATING_PLANS",
                Message = "Create seating plans for every scheduled subject before publishing."
            });
        }

        var duplicateOwnership = planSubjects
            .GroupBy(subject => subject.ExamSubjectId)
            .Where(group => group.Select(subject => subject.SeatingPlanId).Distinct().Count() > 1)
            .ToList();
        foreach (var duplicate in duplicateOwnership)
        {
            readiness.Blockers.Add(new ExaminationSeatingIssueDto
            {
                Code = "DUPLICATE_SUBJECT_OWNERSHIP",
                Message = $"{subjectNamesById.GetValueOrDefault(duplicate.Key, "A subject")} belongs to more than one seating plan.",
                ExamSubjectIds = [duplicate.Key]
            });
        }

        var plannedSubjectIds = planSubjects.Select(subject => subject.ExamSubjectId).ToHashSet();
        var unplannedSubjectIds = exam.ExamSubjects
            .Select(subject => subject.Id)
            .Where(subjectId => !plannedSubjectIds.Contains(subjectId))
            .ToList();
        if (unplannedSubjectIds.Count > 0)
        {
            var names = unplannedSubjectIds
                .Select(subjectId => subjectNamesById.GetValueOrDefault(subjectId, "Subject"));
            readiness.Blockers.Add(new ExaminationSeatingIssueDto
            {
                Code = "UNPLANNED_SUBJECTS",
                Message = $"Assign every subject before publishing. Still unplanned: {string.Join(", ", names)}.",
                ExamSubjectIds = unplannedSubjectIds
            });
        }

        var externalConflicts = await LoadExternalSeatConflictsAsync(exam, context);
        foreach (var plan in plans)
        {
            var ownedSubjectIds = planSubjects
                .Where(subject => subject.SeatingPlanId == plan.Id)
                .Select(subject => subject.ExamSubjectId)
                .Distinct()
                .ToList();
            if (ownedSubjectIds.Count == 0)
            {
                readiness.Blockers.Add(new ExaminationSeatingIssueDto
                {
                    Code = "PLAN_WITHOUT_SUBJECTS",
                    Message = $"{plan.Name} does not contain any examination subject.",
                    SeatingPlanId = plan.Id,
                    SeatingPlanName = plan.Name
                });
                continue;
            }

            var validation = ValidateSeatingPlanWithExternalConflicts(exam, plan, context, externalConflicts[plan.Id]);
            if (validation.IsValid)
                readiness.ReadyPlanCount++;

            foreach (var blocker in validation.Blockers
                .GroupBy(issue => new { issue.Code, issue.Message })
                .Select(group => group.First()))
            {
                readiness.Blockers.Add(new ExaminationSeatingIssueDto
                {
                    Code = blocker.Code,
                    Message = $"{plan.Name}: {blocker.Message}",
                    SeatingPlanId = plan.Id,
                    SeatingPlanName = plan.Name,
                    ExamSubjectIds = ownedSubjectIds
                });
            }

            foreach (var warning in validation.Warnings
                .GroupBy(issue => new { issue.Code, issue.Message })
                .Select(group => group.First()))
            {
                readiness.Warnings.Add(new ExaminationSeatingIssueDto
                {
                    Code = warning.Code,
                    Message = $"{plan.Name}: {warning.Message}",
                    SeatingPlanId = plan.Id,
                    SeatingPlanName = plan.Name,
                    ExamSubjectIds = ownedSubjectIds
                });
            }
        }

        readiness.IsReadyToPublish = readiness.Blockers.Count == 0 &&
            readiness.TotalSubjectCount > 0 &&
            readiness.PlannedSubjectCount == readiness.TotalSubjectCount &&
            readiness.ReadyPlanCount == readiness.TotalPlanCount;
        return readiness;
    }

    public async Task<ExaminationSeatingReadinessDto> ValidateExaminationSeatingAsync(Guid examId)
    {
        var exam = await GetScopedExamAsync(examId);
        return await BuildExaminationSeatingReadinessAsync(exam);
    }

    [UnitOfWork]
    public async Task<SeatingPlanWorkspaceDto> ResetExaminationSeatingDraftAsync(
        Guid examId,
        ResetExaminationSeatingDraftInputDto input)
    {
        await GetScopedExamAsync(examId);
        await ThrowIfExaminationSeatingPublishedAsync(examId);

        var plans = await seatingPlanRepository.GetListAsync(plan => plan.ExamId == examId);
        var planIds = plans.Select(plan => plan.Id).ToHashSet();
        if (planIds.Count > 0)
        {
            var allocations = await seatAllocationRepository.GetListAsync(allocation =>
                allocation.ExamId == examId && planIds.Contains(allocation.SeatingPlanId));
            var subjects = await seatingPlanSubjectRepository.GetListAsync(subject =>
                subject.ExamId == examId && planIds.Contains(subject.SeatingPlanId));

            foreach (var plan in plans)
            {
                await auditLogRepository.InsertAsync(new SeatingPlanAuditLog(
                    guidGenerator.Create(),
                    CurrentTenant.Id,
                    examId,
                    plan.Id,
                    SeatingPlanAuditAction.DraftReset,
                    CurrentUser.Id ?? Guid.Empty,
                    CurrentUser.Name,
                    input.Reason,
                    SerializeAssignmentsSnapshot(allocations.Where(allocation => allocation.SeatingPlanId == plan.Id))), autoSave: false);
            }

            if (allocations.Count > 0)
                await seatAllocationRepository.DeleteManyAsync(allocations, autoSave: false);
            if (subjects.Count > 0)
                await seatingPlanSubjectRepository.DeleteManyAsync(subjects, autoSave: false);
            await seatingPlanRepository.DeleteManyAsync(plans, autoSave: false);
        }

        await CurrentUnitOfWork!.SaveChangesAsync();
        return await GetSeatingPlanWorkspaceAsync(examId);
    }

    [UnitOfWork(true)]
    public async Task<SeatingPlanWorkspaceDto> PublishExaminationSeatingAsync(
        Guid examId,
        PublishSeatingPlanInputDto input)
    {
        await LockSeatingWritesAsync(examId);
        await seatingPlanNotifier.LockPublicationAsync(examId);
        return await PublishExaminationSeatingCoreAsync(await GetScopedExamAsync(examId), input);
    }

    private async Task<SeatingPlanWorkspaceDto> PublishExaminationSeatingCoreAsync(Exam exam, PublishSeatingPlanInputDto input)
    {
        var examId = exam.Id;
        if (await FindSeatingPublicationAsync(examId) != null)
            return await GetSeatingPlanWorkspaceAsync(examId);

        var context = await LoadSeatingReadContextAsync(exam);
        var readiness = await BuildExaminationSeatingReadinessAsync(exam, context);
        if (!readiness.IsReadyToPublish)
        {
            var blockerSummary = string.Join(
                " ",
                readiness.Blockers.Take(8).Select(issue => $"[{issue.Code}] {issue.Message}"));
            throw new UserFriendlyException(
                $"Cannot publish examination seating while blocking issues remain. {blockerSummary}")
            {
                Code = "EXAMINATION_SEATING_NOT_READY"
            };
        }

        var plans = context.Plans.ToList();
        var now = DateTime.UtcNow;
        var userId = CurrentUser.Id ?? Guid.Empty;
        foreach (var plan in plans)
        {
            if (!plan.IsLocked)
                plan.Finalize(userId, now);
            if (plan.Status != SeatingPlanStatus.Published)
                plan.Publish(userId, now);

            await auditLogRepository.InsertAsync(new SeatingPlanAuditLog(
                guidGenerator.Create(),
                CurrentTenant.Id,
                examId,
                plan.Id,
                SeatingPlanAuditAction.ExaminationPublished,
                userId,
                CurrentUser.Name,
                "Published with the complete examination seating arrangement.",
                SerializeAssignmentsSnapshot(context.Allocations.Where(allocation => allocation.SeatingPlanId == plan.Id))), autoSave: false);
        }
        await seatingPlanRepository.UpdateManyAsync(plans, autoSave: false);

        await seatingPublicationRepository.InsertAsync(new ExamSeatingPublication(
            guidGenerator.Create(),
            CurrentTenant.Id,
            examId,
            now,
            userId), autoSave: false);

        await CurrentUnitOfWork!.SaveChangesAsync();
        await seatingPlanNotifier.NotifyAsync(examId, input);
        return await GetSeatingPlanWorkspaceAsync(examId);
    }
}
