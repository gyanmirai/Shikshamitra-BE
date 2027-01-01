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
    public async Task<SeatingPlanDraftResponseDto> GetSeatingPlanDraftAsync(Guid examId, Guid? seatingPlanId = null)
    {
        var exam = await GetScopedExamAsync(examId);
        var plan = await ResolvePlanAsync(exam, seatingPlanId);
        var planSubjects = await GetPlanSubjectsAsync(plan.Id);

        var (total, allocated) = await ComputeCountsAsync(exam, plan.Id);
        var isLocked = plan.IsLocked;
        var isPublished = plan.Status == SeatingPlanStatus.Published;
        var status = ComputeStatus(total, allocated, isLocked, isPublished);

        return new SeatingPlanDraftResponseDto
        {
            SeatingPlanId = plan.Id,
            ExamId = examId,
            Name = plan.Name,
            ScopeType = plan.ScopeType,
            ExamSubjectIds = planSubjects.Select(s => s.ExamSubjectId).ToList(),
            SubjectIds = planSubjects.Select(s => s.SubjectId).ToList(),
            RoomIds = ParseGuidCsv(plan.RoomIdsCsv),
            AllocationRulesJson = plan.AllocationRulesJson,
            ExcludedStudentIds = ParseGuidCsv(plan.ExcludedStudentIdsCsv),
            SpecialRequirementStudentIds = ParseGuidCsv(plan.SpecialRequirementStudentIdsCsv),
            TotalStudents = total,
            AllocatedStudents = allocated,
            PendingStudents = Math.Max(0, total - allocated),
            AllocationProgress = total == 0 ? 0 : (int) Math.Round(allocated / (double) total * 100),
            Status = status,
            IsLocked = isLocked,
            LastModifiedTime = plan.LastModificationTime,
            Version = plan.ConcurrencyStamp
        };
    }

    public async Task<SeatingPlanDraftResponseDto> SaveSeatingPlanDraftAsync(Guid examId, SaveSeatingPlanDraftInputDto input)
    {
        var exam = await GetScopedExamAsync(examId);
        await ThrowIfExaminationSeatingPublishedAsync(examId);
        var plan = await ResolvePlanAsync(exam, input.SeatingPlanId);

        if (!string.IsNullOrWhiteSpace(input.Version) &&
            !string.Equals(plan.ConcurrencyStamp, input.Version, StringComparison.Ordinal))
        {
            throw new UserFriendlyException(
                "This seating plan was modified by someone else since you last loaded it. Refresh to see the latest changes before saving.")
            {
                Code = "SEATING_PLAN_CONCURRENCY_CONFLICT"
            };
        }

        if (input.LastKnownModifiedTime.HasValue &&
            plan.LastModificationTime.HasValue &&
            plan.LastModificationTime.Value != input.LastKnownModifiedTime.Value)
        {
            throw new UserFriendlyException(
                "This seating plan was modified by someone else since you last loaded it. Refresh to see the latest changes before saving.")
            {
                Code = "SEATING_PLAN_CONCURRENCY_CONFLICT"
            };
        }

        await ReopenLegacyPlanDraftAsync(plan);

        if (!string.IsNullOrWhiteSpace(input.Name) || input.ScopeType.HasValue)
        {
            var scopeName = string.IsNullOrWhiteSpace(input.Name) ? plan.Name : input.Name!;
            var scopeType = input.ScopeType ?? plan.ScopeType;
            var nextExamSubjectIds = input.ExamSubjectIds is { Count: > 0 }
                ? NormalizeExamSubjectIds(exam, scopeType, input.ExamSubjectIds)
                : (await GetPlanSubjectsAsync(plan.Id)).Select(s => s.ExamSubjectId).ToList();
            var currentSubjects = await GetPlanSubjectsAsync(plan.Id);
            var allocatedCount = await seatAllocationRepository.CountAsync(a => a.ExamId == examId && a.SeatingPlanId == plan.Id);
            if ((plan.ScopeType != scopeType || HasSubjectSetChanged(currentSubjects, nextExamSubjectIds)) && allocatedCount > 0)
                throw new UserFriendlyException("Remove seat allocations before changing subjects for this seating plan.");

            await EnsureSubjectWiseSubjectsAreAvailableAsync(examId, plan.Id, scopeType, nextExamSubjectIds);
            plan.UpdateScope(scopeName, scopeType);
        }
        if (input.ExamSubjectIds is { Count: > 0 })
        {
            var scopeType = input.ScopeType ?? plan.ScopeType;
            var nextExamSubjectIds = NormalizeExamSubjectIds(exam, scopeType, input.ExamSubjectIds);
            var currentSubjects = await GetPlanSubjectsAsync(plan.Id);
            var allocatedCount = await seatAllocationRepository.CountAsync(a => a.ExamId == examId && a.SeatingPlanId == plan.Id);
            if (HasSubjectSetChanged(currentSubjects, nextExamSubjectIds) && allocatedCount > 0)
                throw new UserFriendlyException("Remove seat allocations before changing subjects for this seating plan.");

            await EnsureSubjectWiseSubjectsAreAvailableAsync(examId, plan.Id, scopeType, nextExamSubjectIds);
            await EnsurePlanSubjectsAsync(exam, plan, nextExamSubjectIds);
        }

        // Validate rooms against the effective subject set, not the plan's old subject set.
        // This matters when a subject-wise plan is switched from one subject to another.
        var effectiveSubjectIdsForRooms = (await GetPlanSubjectsAsync(plan.Id))
            .Select(s => s.ExamSubjectId)
            .ToHashSet();
        var allowedRoomIdsForPlan = exam.ExamSubjects
            .Where(s => effectiveSubjectIdsForRooms.Contains(s.Id))
            .SelectMany(s => s.RoomAssignments)
            .SelectMany(a => a.RoomIds)
            .ToHashSet();
        if (input.RoomIds.Any(roomId => !allowedRoomIdsForPlan.Contains(roomId)))
            throw new UserFriendlyException("One or more selected rooms are not assigned to this seating plan's subjects.");

        var (total, allocated) = await ComputeCountsAsync(exam, plan.Id);
        var status = ComputeStatus(total, allocated, plan.IsLocked, plan.Status == SeatingPlanStatus.Published);

        plan.SaveDraft(ToCsv(input.RoomIds), input.AllocationRulesJson, ToCsv(input.ExcludedStudentIds), ToCsv(input.SpecialRequirementStudentIds), status);
        await seatingPlanRepository.UpdateAsync(plan, autoSave: true);

        return await GetSeatingPlanDraftAsync(examId, plan.Id);
    }

    public async Task<SeatingPlanDraftResponseDto> SaveSeatingPlanBulkAsync(Guid examId, SaveSeatingPlanBulkInputDto input)
    {
        // Keep room replacement and plan metadata in one transaction. The room list is intentionally
        // patch-like: rooms not loaded by the workspace are preserved instead of being cleared.
        using var uow = UnitOfWorkManager.Begin(new AbpUnitOfWorkOptions { IsTransactional = true }, requiresNew: true);
        await LockSeatingWritesAsync(examId);
        var exam = await GetScopedExamAsync(examId);
        await ThrowIfExaminationSeatingPublishedAsync(examId);
        var plan = await ResolvePlanAsync(exam, input.SeatingPlanId);

        if (!string.IsNullOrWhiteSpace(input.Version) &&
            !string.Equals(plan.ConcurrencyStamp, input.Version, StringComparison.Ordinal))
        {
            throw new UserFriendlyException(
                "This seating plan was modified by someone else since you last loaded it. Refresh to see the latest changes before saving.")
            { Code = "SEATING_PLAN_CONCURRENCY_CONFLICT" };
        }

        if (input.LastKnownModifiedTime.HasValue && plan.LastModificationTime.HasValue &&
            plan.LastModificationTime.Value != input.LastKnownModifiedTime.Value)
        {
            throw new UserFriendlyException("This seating plan was modified by someone else since you last loaded it. Refresh to see the latest changes before saving.")
            { Code = "SEATING_PLAN_CONCURRENCY_CONFLICT" };
        }
        await ReopenLegacyPlanDraftAsync(plan);

        var submittedStudentIds = input.Rooms.SelectMany(r => r.Students).Select(s => s.StudentId).ToList();
        if (submittedStudentIds.Count != submittedStudentIds.Distinct().Count())
            throw new UserFriendlyException("A student may appear in only one submitted room.");

        // Apply the subject scope before validating room students. Eligibility is derived from
        // the persisted plan subjects, so validating rooms first rejects valid students when the
        // request is creating or changing a subject-wise plan.
        var draftInput = new SaveSeatingPlanDraftInputDto
        {
            SeatingPlanId = plan.Id,
            Name = input.Name,
            ScopeType = input.ScopeType,
            ExamSubjectIds = input.ExamSubjectIds,
            RoomIds = input.RoomIds,
            AllocationRulesJson = input.AllocationRulesJson,
            ExcludedStudentIds = input.ExcludedStudentIds,
            SpecialRequirementStudentIds = input.SpecialRequirementStudentIds
        };
        await SaveSeatingPlanDraftAsync(examId, draftInput);

        // Free the unique room/seat keys before applying replacements. Updating two occupied
        // seats directly (including a swap) creates a cycle in EF's unique-index ordering.
        var submittedRoomIds = input.Rooms.Select(room => room.RoomId).ToHashSet();
        var saveContext = submittedRoomIds.Count == 0
            ? null
            : await CreateSeatSaveContextAsync(exam, plan, submittedRoomIds);
        var roomPatches = input.Rooms.Select(room => new SaveSeatAllocationRequestDto
        {
            SeatingPlanId = plan.Id, RoomId = room.RoomId, Students = room.Students
        }).ToList();
        foreach (var roomPatch in roomPatches)
            await ValidateSeatAllocationAsync(roomPatch, saveContext!);
        if (submittedRoomIds.Count > 0)
        {
            List<ExamSeatAllocation> existingInSubmittedRooms;
            using (dataFilter.Disable<ISoftDelete>())
            {
                existingInSubmittedRooms = await seatAllocationRepository.GetListAsync(allocation =>
                    allocation.ExamId == examId && allocation.SeatingPlanId == plan.Id &&
                    Enumerable.Contains(submittedRoomIds, allocation.RoomId));

                for (var index = 0; index < existingInSubmittedRooms.Count; index++)
                {
                    var allocation = existingInSubmittedRooms[index];
                    allocation.Update(plan.Id, allocation.RoomId, int.MinValue + index,
                        allocation.BenchId, allocation.IsRoomAssign);
                }

                if (existingInSubmittedRooms.Count > 0)
                    await seatAllocationRepository.UpdateManyAsync(existingInSubmittedRooms, autoSave: true);
            }
        }

        foreach (var roomPatch in roomPatches)
            await SaveSeatAllocationCoreAsync(examId, plan, roomPatch);

        // Recompute status/counts after the room allocations have been applied.
        await SaveSeatingPlanDraftAsync(examId, draftInput);

        await CurrentUnitOfWork!.SaveChangesAsync();
        await uow.CompleteAsync();
        return await GetSeatingPlanDraftAsync(examId, plan.Id);
    }

    private static string ToCsv(List<Guid> ids) => string.Join(",", ids);

    private static List<Guid> ParseGuidCsv(string? csv) =>
        string.IsNullOrWhiteSpace(csv)
            ? []
            : csv.Split(',', StringSplitOptions.RemoveEmptyEntries)
                .Where(s => Guid.TryParse(s, out _))
                .Select(Guid.Parse)
                .ToList();

    private static HashSet<int> ParseIntCsv(string? csv) =>
        string.IsNullOrWhiteSpace(csv)
            ? []
            : csv.Split(',', StringSplitOptions.RemoveEmptyEntries)
                .Where(s => int.TryParse(s, out _))
                .Select(int.Parse)
                .ToHashSet();

    private async Task<List<Room>> GetRoomsInScopeAsync(Guid examId)
    {
        var exam = await GetScopedExamAsync(examId);
        var plan = await ResolvePlanAsync(exam, null);
        var roomIds = ParseGuidCsv(plan.RoomIdsCsv);
        return roomIds.Count > 0
            ? await roomRepository.GetListAsync(r => roomIds.Contains(r.Id))
            : [];
    }

    private async Task<List<Room>> GetRoomsInScopeAsync(Guid examId, Guid? seatingPlanId)
    {
        var exam = await GetScopedExamAsync(examId);
        var plan = await ResolvePlanAsync(exam, seatingPlanId);
        var roomIds = ParseGuidCsv(plan?.RoomIdsCsv);
        return roomIds.Count > 0
            ? await roomRepository.GetListAsync(r => roomIds.Contains(r.Id))
            : [];
    }

    private async Task<List<SeatingPlanSubjectDto>> GetExamSubjectDtosAsync(Exam exam)
    {
        var subjectIds = exam.ExamSubjects.Select(s => s.SubjectId).Distinct().ToList();
        var subjects = subjectIds.Count > 0
            ? await subjectRepository.GetListAsync(s => subjectIds.Contains(s.Id))
            : [];
        var subjectById = subjects.ToDictionary(s => s.Id);

        return exam.ExamSubjects.Select(es =>
        {
            subjectById.TryGetValue(es.SubjectId, out var subject);
            return new SeatingPlanSubjectDto
            {
                ExamSubjectId = es.Id,
                SubjectId = es.SubjectId,
                SubjectName = subject?.Name ?? "Subject",
                ExamDate = es.ExamDate,
                StartTime = es.StartTime,
                EndTime = es.EndTime
            };
        }).ToList();
    }

    private async Task<SeatingPlanScopeDto> ToScopeDtoAsync(Exam exam, ExamSeatingPlan plan)
    {
        var planSubjects = await GetPlanSubjectsAsync(plan.Id);
        var availableSubjects = await GetExamSubjectDtosAsync(exam);
        var availableByExamSubjectId = availableSubjects.ToDictionary(s => s.ExamSubjectId);
        var (total, allocated) = await ComputeCountsAsync(exam, plan.Id);
        return ToScopeDto(exam, plan, planSubjects, availableByExamSubjectId, total, allocated);
    }

    private static SeatingPlanScopeDto ToScopeDto(Exam exam, ExamSeatingPlan plan,
        IEnumerable<ExamSeatingPlanSubject> planSubjects,
        IReadOnlyDictionary<Guid, SeatingPlanSubjectDto> availableByExamSubjectId, int total, int allocated)
    {
        var status = ComputeStatus(total, allocated, plan.IsLocked, plan.Status == SeatingPlanStatus.Published);

        return new SeatingPlanScopeDto
        {
            SeatingPlanId = plan.Id,
            ExamId = exam.Id,
            Name = plan.Name,
            ScopeType = plan.ScopeType,
            Status = status,
            IsLocked = plan.IsLocked,
            Subjects = planSubjects
                .Select(s => availableByExamSubjectId.GetValueOrDefault(s.ExamSubjectId))
                .Where(s => s != null)
                .Select(s => s!)
                .ToList(),
            TotalStudents = total,
            AllocatedStudents = allocated,
            PendingStudents = Math.Max(0, total - allocated),
            AllocationProgress = total == 0 ? 0 : (int) Math.Round(allocated / (double) total * 100)
        };
    }

    public async Task<SeatingPlanScopeListResponseDto> GetSeatingPlanScopesAsync(Guid examId)
    {
        var exam = await GetScopedExamAsync(examId);
        if (await FindSeatingPublicationAsync(examId) == null)
            await EnsureDefaultPlanAsync(exam);

        var plans = await seatingPlanRepository.GetListAsync(p => p.ExamId == examId);
        var availableSubjects = await GetExamSubjectDtosAsync(exam);
        var availableById = availableSubjects.ToDictionary(subject => subject.ExamSubjectId);
        if (plans.Count == 0)
            return new SeatingPlanScopeListResponseDto { ExamId = examId, AvailableSubjects = availableSubjects, Items = [] };

        var planIds = plans.Select(plan => plan.Id).ToArray();
        var subjects = await seatingPlanSubjectRepository.GetListAsync(subject => Enumerable.Contains(planIds, subject.SeatingPlanId));
        var subjectsByPlan = subjects.ToLookup(subject => subject.SeatingPlanId);
        var (students, selections) = await LoadSeatingRosterAsync(exam, subjects);
        var allocations = await AsyncExecuter.ToListAsync((await seatAllocationRepository.GetQueryableAsync())
            .Where(allocation => allocation.ExamId == examId && Enumerable.Contains(planIds, allocation.SeatingPlanId))
            .GroupBy(allocation => allocation.SeatingPlanId)
            .Select(group => new { PlanId = group.Key, Count = group.Count() }));
        var allocationsByPlan = allocations.ToDictionary(row => row.PlanId, row => row.Count);
        var items = plans.OrderBy(plan => plan.ScopeType).ThenBy(plan => plan.Name)
            .Select(plan => ToScopeDto(exam, plan, subjectsByPlan[plan.Id], availableById,
                GetEligibleStudentIds(exam, plan, subjectsByPlan[plan.Id], students, selections).Count,
                allocationsByPlan.GetValueOrDefault(plan.Id)))
            .ToList();

        return new SeatingPlanScopeListResponseDto
        {
            ExamId = examId,
            AvailableSubjects = availableSubjects,
            Items = items
        };
    }

    public async Task<SeatingPlanScopeDto> SaveSeatingPlanScopeAsync(Guid examId, SaveSeatingPlanScopeInputDto input)
    {
        var exam = await GetScopedExamAsync(examId);
        await ThrowIfExaminationSeatingPublishedAsync(examId);
        var examSubjectIds = NormalizeExamSubjectIds(exam, input.ScopeType, input.ExamSubjectIds);

        ExamSeatingPlan plan;
        if (input.SeatingPlanId.HasValue)
        {
            plan = await seatingPlanRepository.FindAsync(p => p.ExamId == examId && p.Id == input.SeatingPlanId.Value)
                ?? throw new UserFriendlyException("Seating plan not found.");
            await ReopenLegacyPlanDraftAsync(plan);

            var currentSubjects = await GetPlanSubjectsAsync(plan.Id);
            var allocatedCount = await seatAllocationRepository.CountAsync(a => a.ExamId == examId && a.SeatingPlanId == plan.Id);
            var subjectSetChanged = plan.ScopeType != input.ScopeType ||
                HasSubjectSetChanged(currentSubjects, examSubjectIds);
            if (subjectSetChanged && allocatedCount > 0)
            {
                if (!input.ResetAllocationsWhenSubjectsChange)
                    throw new UserFriendlyException("Changing subjects clears this plan's seat allocations. Confirm the reset and try again.");

                var allocations = await seatAllocationRepository.GetListAsync(allocation =>
                    allocation.ExamId == examId && allocation.SeatingPlanId == plan.Id);
                if (allocations.Count > 0)
                    await seatAllocationRepository.DeleteManyAsync(allocations, autoSave: true);
                plan.SaveDraft(string.Empty, "{}", string.Empty, string.Empty, SeatingPlanStatus.NotStarted);
            }

            await EnsureSubjectWiseSubjectsAreAvailableAsync(examId, plan.Id, input.ScopeType, examSubjectIds);
            plan.UpdateScope(input.Name, input.ScopeType);
            await seatingPlanRepository.UpdateAsync(plan, autoSave: true);
        }
        else
        {
            var matchingPlan = await FindMatchingPlanAsync(examId, input.ScopeType, examSubjectIds);
            if (matchingPlan == null)
            {
                await EnsureSubjectWiseSubjectsAreAvailableAsync(examId, null, input.ScopeType, examSubjectIds);
                plan = new ExamSeatingPlan(guidGenerator.Create(), CurrentTenant.Id, examId, input.Name, input.ScopeType);
                await seatingPlanRepository.InsertAsync(plan, autoSave: true);
            }
            else if (!matchingPlan.IsLocked && !string.Equals(matchingPlan.Name, input.Name, StringComparison.Ordinal))
            {
                plan = matchingPlan;
                plan.UpdateScope(input.Name, input.ScopeType);
                await seatingPlanRepository.UpdateAsync(plan, autoSave: true);
            }
            else
            {
                plan = matchingPlan;
            }
        }

        await EnsurePlanSubjectsAsync(exam, plan, examSubjectIds);
        return await ToScopeDtoAsync(exam, plan);
    }

    public async Task DeleteSeatingPlanScopeAsync(Guid examId, Guid seatingPlanId)
    {
        await GetScopedExamAsync(examId);
        await ThrowIfExaminationSeatingPublishedAsync(examId);
        var plan = await seatingPlanRepository.FindAsync(p => p.ExamId == examId && p.Id == seatingPlanId)
            ?? throw new UserFriendlyException("Seating plan not found.");
        var allocations = await seatAllocationRepository.CountAsync(a => a.SeatingPlanId == seatingPlanId);
        if (allocations > 0)
            throw new UserFriendlyException("Remove seat allocations before deleting this seating plan.");

        var subjects = await seatingPlanSubjectRepository.GetListAsync(s => s.SeatingPlanId == seatingPlanId);
        if (subjects.Count > 0)
            await seatingPlanSubjectRepository.DeleteManyAsync(subjects, autoSave: true);
        await seatingPlanRepository.DeleteAsync(plan, autoSave: true);
    }

    private static int UsableCapacity(Room room) => RoomSeatingLayout.GetUsableCapacity(room);
}
