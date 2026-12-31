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
    /// <summary>
    /// Builds the V2 guided workspace without creating or mutating a legacy default plan.
    /// All summary values for a session come from the same plan/allocation snapshot.
    /// </summary>
    public async Task<SeatingPlanWorkspaceDto> GetSeatingPlanWorkspaceAsync(
        Guid examId,
        Guid? seatingPlanId = null)
    {
        var exam = await GetScopedExamAsync(examId);
        var publication = await FindSeatingPublicationAsync(examId);
        var isExaminationPublished = publication != null;
        var standard = await standardRepository.FindAsync(exam.StandardId);
        var subjectDtos = await GetExamSubjectDtosAsync(exam);
        var subjectDtoById = subjectDtos.ToDictionary(subject => subject.ExamSubjectId);
        var examSubjectsById = exam.ExamSubjects.ToDictionary(subject => subject.Id);

        var plans = await seatingPlanRepository.GetListAsync(plan => plan.ExamId == examId);
        if (seatingPlanId.HasValue && plans.All(plan => plan.Id != seatingPlanId.Value))
            throw new UserFriendlyException("Seating plan not found for this exam.");

        var planIds = plans.Select(plan => plan.Id).ToHashSet();
        var context = await LoadSeatingReadContextAsync(exam, plans);
        var planSubjects = context.Subjects.Where(subject => planIds.Contains(subject.SeatingPlanId)).ToList();
        var subjectIdsByPlan = planSubjects
            .GroupBy(subject => subject.SeatingPlanId)
            .ToDictionary(
                group => group.Key,
                group => group.Select(subject => subject.ExamSubjectId).ToHashSet());

        var allocations = context.Allocations.Where(allocation => planIds.Contains(allocation.SeatingPlanId)).ToList();
        var allocationsByPlan = allocations
            .GroupBy(allocation => allocation.SeatingPlanId)
            .ToDictionary(group => group.Key, group => group.ToList());
        var planCounts = new Dictionary<Guid, (int total, int allocated)>();
        foreach (var plan in plans)
        {
            planCounts[plan.Id] = (
                GetEligibleStudentIds(exam, plan, context).Count,
                allocationsByPlan.GetValueOrDefault(plan.Id)?.Count ?? 0);
        }

        var allDivisionIds = exam.ExamDivisions.Select(division => division.DivisionId)
            .Concat(exam.ExamSubjects.SelectMany(subject => subject.RoomAssignments).Select(row => row.DivisionId))
            .Distinct()
            .ToList();
        var divisions = allDivisionIds.Count == 0
            ? []
            : await divisionRepository.GetListAsync(division => allDivisionIds.Contains(division.Id));
        var divisionsById = divisions.ToDictionary(division => division.Id);
        var students = context.Students;
        var rooms = context.Rooms;
        var roomsById = rooms.ToDictionary(room => room.Id);

        var sessions = new List<SeatingPlanSessionDto>();
        var sessionGroups = exam.ExamSubjects
            .GroupBy(ExamSeatingSchedule.BuildSessionKey)
            .OrderBy(group => group.Min(subject => subject.ExamDate ?? DateTime.MaxValue))
            .ThenBy(group => group.Min(subject => subject.StartTime ?? DateTime.MaxValue))
            .ToList();

        foreach (var group in sessionGroups)
        {
            var sessionSubjects = group.ToList();
            var sessionSubjectIds = sessionSubjects.Select(subject => subject.Id).ToHashSet();
            var exactPlans = plans
                .Where(plan => subjectIdsByPlan.TryGetValue(plan.Id, out var ids) && ids.SetEquals(sessionSubjectIds))
                .OrderBy(plan => plan.ScopeType == SeatingPlanScopeType.AllSubjects ? 1 : 0)
                .ThenBy(plan => plan.CreationTime)
                .ToList();
            var sessionPlan = exactPlans.FirstOrDefault();

            var overlappingPlans = plans
                .Where(plan => subjectIdsByPlan.TryGetValue(plan.Id, out var ids) &&
                    ExamSeatingSchedule.PlanSchedulesOverlap(sessionSubjectIds, ids, examSubjectsById))
                .ToList();
            var requiresMigration = exactPlans.Count > 1 || overlappingPlans.Any(plan =>
                plan.Id != sessionPlan?.Id &&
                (plan.ScopeType != SeatingPlanScopeType.AllSubjects ||
                 allocationsByPlan.GetValueOrDefault(plan.Id)?.Count > 0));

            var sessionDivisionIds = sessionSubjects
                .SelectMany(subject => subject.RoomAssignments)
                .Select(row => row.DivisionId)
                .Distinct()
                .ToList();
            if (sessionDivisionIds.Count == 0)
                sessionDivisionIds = exam.ExamDivisions.Select(division => division.DivisionId).Distinct().ToList();

            var totalStudents = students.Count(student =>
                student.DivisionId.HasValue && sessionDivisionIds.Contains(student.DivisionId.Value));
            var planAllocations = sessionPlan == null
                ? []
                : allocationsByPlan.GetValueOrDefault(sessionPlan.Id) ?? [];
            if (sessionPlan != null)
                totalStudents = planCounts[sessionPlan.Id].total;

            var selectedRoomIds = sessionPlan == null
                ? []
                : ParseGuidCsv(sessionPlan.RoomIdsCsv).Distinct().ToList();
            var configuredRoomIds = sessionSubjects
                .SelectMany(subject => subject.RoomAssignments)
                .SelectMany(row => row.RoomIds)
                .Distinct()
                .ToList();
            var assignedDivisionsByRoom = GetAssignedDivisionsByRoom(sessionSubjects);
            var capacityRoomIds = selectedRoomIds.Count > 0 ? selectedRoomIds : configuredRoomIds;
            var usableCapacity = capacityRoomIds
                .Where(roomsById.ContainsKey)
                .Sum(roomId => UsableCapacity(roomsById[roomId]));
            var roomsUsed = selectedRoomIds.Count > 0
                ? selectedRoomIds.Count
                : planAllocations.Select(allocation => allocation.RoomId).Distinct().Count();
            var allocatedStudents = planAllocations.Select(allocation => allocation.StudentId).Distinct().Count();
            var hasCompleteSchedule = sessionSubjects.All(subject =>
                subject.ExamDate.HasValue && subject.StartTime.HasValue && subject.EndTime.HasValue);

            var issues = new List<SeatingWorkspaceIssueDto>();
            if (!hasCompleteSchedule)
                issues.Add(new SeatingWorkspaceIssueDto
                {
                    Code = "INCOMPLETE_SCHEDULE",
                    Severity = "blocker",
                    Title = "Complete the examination schedule",
                    Message = "Every subject in this session needs a date, start time, and end time before seating can be prepared.",
                    ActionCode = "OPEN_EXAM_SCHEDULE",
                    ActionLabel = "Complete schedule"
                });
            if (totalStudents == 0)
                issues.Add(new SeatingWorkspaceIssueDto
                {
                    Code = "NO_ELIGIBLE_STUDENTS",
                    Severity = "blocker",
                    Title = "No eligible students found",
                    Message = "Check the selected divisions and subject eligibility before preparing seating.",
                    ActionCode = "REVIEW_ELIGIBILITY",
                    ActionLabel = "Review students"
                });
            if (configuredRoomIds.Count == 0)
                issues.Add(new SeatingWorkspaceIssueDto
                {
                    Code = "NO_ROOMS_CONFIGURED",
                    Severity = "blocker",
                    Title = "Configure rooms for this session",
                    Message = "The scheduled subjects do not have any examination rooms available.",
                    ActionCode = "OPEN_ROOM_ASSIGNMENTS",
                    ActionLabel = "Configure rooms"
                });
            if (usableCapacity > 0 && usableCapacity < totalStudents)
                issues.Add(new SeatingWorkspaceIssueDto
                {
                    Code = "ROOM_CAPACITY_SHORTAGE",
                    Severity = "blocker",
                    Title = "More room capacity is required",
                    Message = $"This session needs {totalStudents} seats but the configured rooms provide {usableCapacity} usable seats.",
                    ActionCode = "CHOOSE_ROOMS",
                    ActionLabel = "Choose more rooms"
                });
            if (requiresMigration)
                issues.Add(new SeatingWorkspaceIssueDto
                {
                    Code = "LEGACY_PLAN_REQUIRES_MIGRATION",
                    Severity = "blocker",
                    Title = "Review an overlapping legacy plan",
                    Message = "An existing plan covers this time together with another subject or session. Review it before preparing the guided session plan.",
                    ActionCode = "REVIEW_LEGACY_PLAN",
                    ActionLabel = "Review existing plan",
                    RelatedSeatingPlanId = overlappingPlans.FirstOrDefault(plan => plan.Id != sessionPlan?.Id)?.Id
                });

            sessions.Add(new SeatingPlanSessionDto
            {
                SessionKey = group.Key,
                ExamDate = sessionSubjects.FirstOrDefault()?.ExamDate,
                StartTime = sessionSubjects.FirstOrDefault()?.StartTime,
                EndTime = sessionSubjects.FirstOrDefault()?.EndTime,
                HasCompleteSchedule = hasCompleteSchedule,
                Subjects = sessionSubjects.Select(subject => subjectDtoById[subject.Id]).ToList(),
                Divisions = sessionDivisionIds
                    .Where(divisionsById.ContainsKey)
                    .Select(divisionId => new DivisionLiteDto
                    {
                        Id = divisionId,
                        Name = divisionsById[divisionId].Name
                    })
                    .OrderBy(division => division.Name, StringComparer.OrdinalIgnoreCase)
                    .ToList(),
                AvailableRooms = configuredRoomIds
                    .Where(roomsById.ContainsKey)
                    .Select(roomId => roomsById[roomId])
                    .OrderBy(room => room.RoomName, StringComparer.OrdinalIgnoreCase)
                    .Select(room => new SeatingPlanRoomOptionDto
                    {
                        RoomId = room.Id,
                        RoomName = room.RoomName,
                        Capacity = RoomSeatingLayout.GetCapacity(room),
                        UsableCapacity = UsableCapacity(room),
                        DisabledSeats = ParseIntCsv(room.DisabledSeatNumbersCsv).Count,
                        DivisionIds = assignedDivisionsByRoom[room.Id].Distinct().ToList()
                    })
                    .ToList(),
                SelectedRoomIds = selectedRoomIds,
                AllocationRulesJson = sessionPlan?.AllocationRulesJson,
                SeatingPlanId = sessionPlan?.Id,
                SeatingPlanName = sessionPlan?.Name,
                Status = sessionPlan == null
                    ? SeatingPlanStatus.NotStarted
                    : ComputeStatus(
                        totalStudents,
                        allocatedStudents,
                        isExaminationPublished,
                        isExaminationPublished),
                IsLocked = isExaminationPublished,
                RequiresMigration = requiresMigration,
                CanPrepare = !isExaminationPublished && hasCompleteSchedule && totalStudents > 0 &&
                    configuredRoomIds.Count > 0 && !requiresMigration,
                TotalStudents = totalStudents,
                AllocatedStudents = allocatedStudents,
                PendingStudents = Math.Max(0, totalStudents - allocatedStudents),
                RoomsUsed = roomsUsed,
                UsableCapacity = usableCapacity,
                EmptySeats = Math.Max(0, usableCapacity - allocatedStudents),
                Utilization = usableCapacity == 0
                    ? 0
                    : (int)Math.Round(allocatedStudents / (double)usableCapacity * 100),
                Issues = issues
            });
        }

        var subjectOwnerCounts = planSubjects
            .GroupBy(subject => subject.ExamSubjectId)
            .ToDictionary(group => group.Key, group => group.Select(subject => subject.SeatingPlanId).Distinct().Count());
        var planGroups = new List<SeatingPlanGroupDto>();
        foreach (var plan in plans.OrderBy(plan => plan.CreationTime))
        {
            var planSubjectIds = subjectIdsByPlan.GetValueOrDefault(plan.Id) ?? [];
            if (plan.ScopeType == SeatingPlanScopeType.AllSubjects && planSubjectIds.Count == 0)
                planSubjectIds = exam.ExamSubjects.Select(subject => subject.Id).ToHashSet();

            var planExamSubjects = exam.ExamSubjects
                .Where(subject => planSubjectIds.Contains(subject.Id))
                .ToList();
            var planSubjectDtos = planExamSubjects
                .Where(subject => subjectDtoById.ContainsKey(subject.Id))
                .Select(subject => subjectDtoById[subject.Id])
                .OrderBy(subject => subject.ExamDate ?? DateTime.MaxValue)
                .ThenBy(subject => subject.StartTime ?? DateTime.MaxValue)
                .ThenBy(subject => subject.SubjectName, StringComparer.OrdinalIgnoreCase)
                .ToList();
            var planDivisionIds = planExamSubjects
                .SelectMany(subject => subject.RoomAssignments)
                .Select(row => row.DivisionId)
                .Distinct()
                .ToList();
            if (planDivisionIds.Count == 0)
                planDivisionIds = exam.ExamDivisions.Select(division => division.DivisionId).Distinct().ToList();

            var planAllocations = allocationsByPlan.GetValueOrDefault(plan.Id) ?? [];
            var totalStudents = planCounts[plan.Id].total;
            var allocatedStudents = planAllocations.Select(allocation => allocation.StudentId).Distinct().Count();
            var selectedRoomIds = ParseGuidCsv(plan.RoomIdsCsv).Distinct().ToList();
            var configuredRoomIds = planExamSubjects
                .SelectMany(subject => subject.RoomAssignments)
                .SelectMany(row => row.RoomIds)
                .Distinct()
                .ToList();
            var availablePlanRoomIds = configuredRoomIds.Concat(selectedRoomIds).Distinct().ToList();
            var assignedDivisionsByRoom = GetAssignedDivisionsByRoom(planExamSubjects);
            var capacityRoomIds = selectedRoomIds.Count > 0 ? selectedRoomIds : configuredRoomIds;
            var usableCapacity = capacityRoomIds
                .Where(roomsById.ContainsKey)
                .Sum(roomId => UsableCapacity(roomsById[roomId]));
            var roomsUsed = selectedRoomIds.Count > 0
                ? selectedRoomIds.Count
                : planAllocations.Select(allocation => allocation.RoomId).Distinct().Count();
            var hasCompleteSchedule = planExamSubjects.Count > 0 && planExamSubjects.All(subject =>
                subject.ExamDate.HasValue && subject.StartTime.HasValue && subject.EndTime.HasValue);
            var hasDuplicateOwnership = planSubjectIds.Any(subjectId =>
                subjectOwnerCounts.GetValueOrDefault(subjectId, 0) > 1);

            var issues = new List<SeatingWorkspaceIssueDto>();
            if (!hasCompleteSchedule)
                issues.Add(new SeatingWorkspaceIssueDto
                {
                    Code = "INCOMPLETE_SCHEDULE",
                    Severity = "blocker",
                    Title = "Complete the examination schedule",
                    Message = "Every selected subject needs a date, start time, and end time before seating can be configured.",
                    ActionCode = "OPEN_EXAM_SCHEDULE",
                    ActionLabel = "Complete schedule"
                });
            if (totalStudents == 0)
                issues.Add(new SeatingWorkspaceIssueDto
                {
                    Code = "NO_ELIGIBLE_STUDENTS",
                    Severity = "blocker",
                    Title = "No eligible students found",
                    Message = "Check the divisions and subject eligibility for this plan.",
                    ActionCode = "REVIEW_ELIGIBILITY",
                    ActionLabel = "Review students"
                });
            if (availablePlanRoomIds.Count == 0)
                issues.Add(new SeatingWorkspaceIssueDto
                {
                    Code = "NO_ROOMS_CONFIGURED",
                    Severity = "blocker",
                    Title = "Configure examination rooms",
                    Message = "None of the selected subjects has an examination room available.",
                    ActionCode = "OPEN_ROOM_ASSIGNMENTS",
                    ActionLabel = "Configure rooms"
                });
            if (usableCapacity > 0 && usableCapacity < totalStudents)
                issues.Add(new SeatingWorkspaceIssueDto
                {
                    Code = "ROOM_CAPACITY_SHORTAGE",
                    Severity = "blocker",
                    Title = "More room capacity is required",
                    Message = $"This plan needs {totalStudents} seats but the selected rooms provide {usableCapacity} usable seats.",
                    ActionCode = "CHOOSE_ROOMS",
                    ActionLabel = "Choose more rooms"
                });
            if (hasDuplicateOwnership)
                issues.Add(new SeatingWorkspaceIssueDto
                {
                    Code = "DUPLICATE_SUBJECT_OWNERSHIP",
                    Severity = "blocker",
                    Title = "A subject belongs to more than one plan",
                    Message = "Move each subject into exactly one active seating plan before continuing.",
                    ActionCode = "REVIEW_PLAN_SUBJECTS",
                    ActionLabel = "Review plans"
                });

            var status = ComputeStatus(
                totalStudents,
                allocatedStudents,
                isExaminationPublished,
                isExaminationPublished);
            if (status != SeatingPlanStatus.Published && issues.Any(issue => issue.Severity == "blocker"))
                status = SeatingPlanStatus.NeedsAttention;

            planGroups.Add(new SeatingPlanGroupDto
            {
                SeatingPlanId = plan.Id,
                Name = plan.Name,
                ScopeType = plan.ScopeType,
                Status = status,
                IsLocked = isExaminationPublished,
                HasCompleteSchedule = hasCompleteSchedule,
                CanConfigure = !isExaminationPublished && hasCompleteSchedule && totalStudents > 0 &&
                    availablePlanRoomIds.Count > 0 && !hasDuplicateOwnership,
                ScheduleCount = planExamSubjects.Select(ExamSeatingSchedule.BuildSessionKey).Distinct().Count(),
                Subjects = planSubjectDtos,
                Divisions = planDivisionIds
                    .Where(divisionsById.ContainsKey)
                    .Select(divisionId => new DivisionLiteDto
                    {
                        Id = divisionId,
                        Name = divisionsById[divisionId].Name
                    })
                    .OrderBy(division => division.Name, StringComparer.OrdinalIgnoreCase)
                    .ToList(),
                AvailableRooms = availablePlanRoomIds
                    .Where(roomsById.ContainsKey)
                    .Select(roomId => roomsById[roomId])
                    .OrderBy(room => room.RoomName, StringComparer.OrdinalIgnoreCase)
                    .Select(room => new SeatingPlanRoomOptionDto
                    {
                        RoomId = room.Id,
                        RoomName = room.RoomName,
                        Capacity = RoomSeatingLayout.GetCapacity(room),
                        UsableCapacity = UsableCapacity(room),
                        DisabledSeats = ParseIntCsv(room.DisabledSeatNumbersCsv).Count,
                        DivisionIds = assignedDivisionsByRoom[room.Id].Distinct().ToList()
                    })
                    .ToList(),
                SelectedRoomIds = selectedRoomIds,
                AllocationRulesJson = plan.AllocationRulesJson,
                TotalStudents = totalStudents,
                AllocatedStudents = allocatedStudents,
                PendingStudents = Math.Max(0, totalStudents - allocatedStudents),
                RoomsUsed = roomsUsed,
                UsableCapacity = usableCapacity,
                EmptySeats = Math.Max(0, usableCapacity - allocatedStudents),
                Utilization = usableCapacity == 0
                    ? 0
                    : (int)Math.Round(allocatedStudents / (double)usableCapacity * 100),
                Issues = issues
            });
        }

        var selectedPlan = seatingPlanId.HasValue
            ? plans.First(plan => plan.Id == seatingPlanId.Value)
            : null;

        return new SeatingPlanWorkspaceDto
        {
            ExamId = exam.Id,
            ExamName = exam.ExamName,
            StandardId = exam.StandardId,
            StandardName = standard?.Name ?? string.Empty,
            SelectedSeatingPlanId = selectedPlan?.Id,
            Version = selectedPlan?.ConcurrencyStamp,
            AvailableSubjects = subjectDtos,
            Plans = planGroups,
            Sessions = sessions,
            Readiness = await BuildExaminationSeatingReadinessAsync(
                exam, publication, plans, planSubjects, subjectDtos, planCounts, context)
        };
    }
}
