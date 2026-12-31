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
    /// Server-side capacity + conflict validation (spec §16) — the authoritative check finalize
    /// must pass. Mirrors the client-side adapter in the FE's utils/validate.ts so both surfaces
    /// agree, but this is the one that actually gates finalization.
    /// </summary>
    public async Task<SeatingValidationResponseDto> ValidateSeatingPlanAsync(Guid examId, Guid? seatingPlanId = null)
    {
        var exam = await GetScopedExamAsync(examId);
        var plan = await ResolvePlanAsync(exam, seatingPlanId);
        var context = await LoadSeatingReadContextAsync(exam);
        var externalConflicts = await LoadExternalSeatConflictsAsync(exam, context);
        return ValidateSeatingPlanWithExternalConflicts(exam, plan, context, externalConflicts[plan.Id]);
    }

    private static SeatingValidationResponseDto ValidateSeatingPlanWithExternalConflicts(
        Exam exam, ExamSeatingPlan plan, SeatingReadContext context, IEnumerable<ExamSeatAllocation> conflicts)
    {
        var validation = ValidateSeatingPlanFromContext(exam, plan, context);
        foreach (var allocation in conflicts)
        {
            validation.Blockers.Add(new SeatingValidationIssueDto
            {
                Code = "ROOM_SEAT_TIME_CONFLICT",
                Message = $"Seat {allocation.SeatNumber} is already allocated to another examination at the same time.",
                StudentId = allocation.StudentId,
                RoomId = allocation.RoomId,
                SeatId = $"{allocation.RoomId}:{allocation.SeatNumber}",
                SeatNumber = allocation.SeatNumber,
                SuggestedActionCode = "MOVE_TO_NEXT_AVAILABLE_SEAT",
                SuggestedActionLabel = "Choose the next available seat"
            });
        }
        validation.IsValid = validation.Blockers.Count == 0;
        return validation;
    }

    private Task LockSeatingWritesAsync(Guid examId) =>
        LazyServiceProvider.LazyGetRequiredService<IAdmissionAssessmentResourceLock>()
            .AcquireAsync(CurrentTenant.Id, [examId]);

    private static SeatingValidationResponseDto ValidateSeatingPlanFromContext(Exam exam, ExamSeatingPlan plan, SeatingReadContext context)
    {
        var blockers = new List<SeatingValidationIssueDto>();
        var warnings = new List<SeatingValidationIssueDto>();
        var roomIds = ParseGuidCsv(plan.RoomIdsCsv).ToHashSet();
        var rooms = context.Rooms.Where(room => roomIds.Contains(room.Id)).ToList();
        var roomsById = rooms.ToDictionary(r => r.Id);
        var allocations = context.Allocations.Where(allocation => allocation.SeatingPlanId == plan.Id).ToList();
        var eligibleStudentIds = GetEligibleStudentIds(exam, plan, context);

        if (eligibleStudentIds.Count == 0)
            blockers.Add(new SeatingValidationIssueDto { Code = "NO_ELIGIBLE_STUDENTS", Message = "This seating plan has no eligible students." });
        if (rooms.Count == 0)
            blockers.Add(new SeatingValidationIssueDto { Code = "NO_ROOMS_IN_SCOPE", Message = "Select at least one room before finalizing the seating plan." });

        foreach (var alloc in allocations.Where(a => !eligibleStudentIds.Contains(a.StudentId)))
            blockers.Add(new SeatingValidationIssueDto
            {
                Code = "STUDENT_NOT_ELIGIBLE",
                Message = "An allocation belongs to a student outside this plan's eligible subject/division scope.",
                StudentId = alloc.StudentId,
                RoomId = alloc.RoomId,
                SeatId = $"{alloc.RoomId}:{alloc.SeatNumber}"
            });

        var assignedStudentIds = allocations.Select(a => a.StudentId).ToHashSet();
        foreach (var missingStudentId in eligibleStudentIds.Except(assignedStudentIds))
            blockers.Add(new SeatingValidationIssueDto
            {
                Code = "STUDENT_NOT_ALLOCATED",
                Message = "An eligible student has not been assigned a seat.",
                StudentId = missingStudentId
            });

        // Two students on the same seat in the same room.
        var bySeat = allocations.GroupBy(a => (a.RoomId, a.SeatNumber));
        foreach (var group in bySeat.Where(g => g.Count() > 1))
        {
            foreach (var alloc in group)
            {
                blockers.Add(new SeatingValidationIssueDto
                {
                    Code = "SEAT_DOUBLE_BOOKED",
                    Message = "Two students are assigned to the same seat.",
                    StudentId = alloc.StudentId,
                    RoomId = alloc.RoomId,
                    SeatId = $"{alloc.RoomId}:{alloc.SeatNumber}"
                });
            }
        }

        // Capacity + utilization per room in scope.
        foreach (var room in rooms)
        {
            var usable = UsableCapacity(room);
            var occupied = allocations.Count(a => a.RoomId == room.Id);
            if (occupied > usable)
            {
                blockers.Add(new SeatingValidationIssueDto
                {
                    Code = "ROOM_CAPACITY_EXCEEDED",
                    Message = $"Room {room.RoomName} has more students allocated than usable seats.",
                    RoomId = room.Id
                });
            }
            else if (usable > 0 && occupied / (double) usable < 0.4)
            {
                warnings.Add(new SeatingValidationIssueDto
                {
                    Code = "ROOM_LOW_UTILIZATION",
                    Message = $"Room {room.RoomName} utilization is below 40%.",
                    RoomId = room.Id
                });
            }
        }

        foreach (var alloc in allocations.Where(a => roomsById.ContainsKey(a.RoomId)))
        {
            var room = roomsById[alloc.RoomId];
            var totalSeats = RoomSeatingLayout.GetCapacity(room);
            if (alloc.SeatNumber <= 0 || alloc.SeatNumber > totalSeats ||
                ParseIntCsv(room.DisabledSeatNumbersCsv).Contains(alloc.SeatNumber) ||
                ParseIntCsv(room.ReservedSeatNumbersCsv).Contains(alloc.SeatNumber))
            {
                blockers.Add(new SeatingValidationIssueDto
                {
                    Code = "SEAT_UNAVAILABLE",
                    Message = "An allocation uses a seat outside the room layout or an unavailable seat.",
                    StudentId = alloc.StudentId,
                    RoomId = alloc.RoomId,
                    SeatId = $"{alloc.RoomId}:{alloc.SeatNumber}"
                });
            }
        }

        // Allocated to a room outside the plan's current scope.
        foreach (var alloc in allocations.Where(a => !roomsById.ContainsKey(a.RoomId)))
        {
            warnings.Add(new SeatingValidationIssueDto
            {
                Code = "ROOM_OUTSIDE_PLAN_SCOPE",
                Message = "Student is allocated to a room no longer selected for this plan.",
                StudentId = alloc.StudentId,
                RoomId = alloc.RoomId
            });
        }

        // Same room/seat reused by another seating plan whose subjects run at the same time.
        var currentPlanSubjectIds = context.Subjects.Where(subject => subject.SeatingPlanId == plan.Id).Select(subject => subject.ExamSubjectId).ToList();
        var examSubjectsById = exam.ExamSubjects.ToDictionary(s => s.Id);
        var otherPlanSubjects = context.Subjects.Where(subject => subject.SeatingPlanId != plan.Id).ToList();
        var overlappingPlanIds = otherPlanSubjects
            .GroupBy(s => s.SeatingPlanId)
            .Where(group => ExamSeatingSchedule.PlanSchedulesOverlap(
                currentPlanSubjectIds,
                group.Select(s => s.ExamSubjectId).ToList(),
                examSubjectsById))
            .Select(group => group.Key)
            .ToHashSet();

        if (overlappingPlanIds.Count > 0)
        {
            var otherAllocations = context.Allocations.Where(allocation => overlappingPlanIds.Contains(allocation.SeatingPlanId)).ToList();
            var relatedPlans = context.Plans.Where(relatedPlan => overlappingPlanIds.Contains(relatedPlan.Id)).ToList();
            var relatedPlansById = relatedPlans.ToDictionary(plan => plan.Id);
            var currentSeatKeys = allocations
                .GroupBy(a => (a.RoomId, a.SeatNumber))
                .ToDictionary(g => g.Key, g => g.First());
            var otherAllocationsBySeat = otherAllocations
                .GroupBy(allocation => (allocation.RoomId, allocation.SeatNumber))
                .ToDictionary(group => group.Key, group => group.ToList());
            var currentSchedule = currentPlanSubjectIds
                .Where(examSubjectsById.ContainsKey)
                .Select(subjectId => examSubjectsById[subjectId])
                .FirstOrDefault();

            foreach (var currentSeat in currentSeatKeys)
            {
                if (!otherAllocationsBySeat.TryGetValue(currentSeat.Key, out var conflictingAllocations))
                    continue;

                var relatedAllocation = conflictingAllocations.First();
                relatedPlansById.TryGetValue(relatedAllocation.SeatingPlanId, out var relatedPlan);
                roomsById.TryGetValue(currentSeat.Value.RoomId, out var room);

                blockers.Add(new SeatingValidationIssueDto
                {
                    Code = "ROOM_SEAT_TIME_CONFLICT",
                    Message = $"{room?.RoomName ?? "This room"} seat {currentSeat.Value.SeatNumber} is already used by {relatedPlan?.Name ?? "another seating plan"} at the same examination time.",
                    StudentId = currentSeat.Value.StudentId,
                    RoomId = currentSeat.Value.RoomId,
                    RoomName = room?.RoomName,
                    SeatId = $"{currentSeat.Value.RoomId}:{currentSeat.Value.SeatNumber}",
                    SeatNumber = currentSeat.Value.SeatNumber,
                    RelatedSeatingPlanId = relatedPlan?.Id,
                    RelatedSeatingPlanName = relatedPlan?.Name,
                    ExamDate = currentSchedule?.ExamDate,
                    StartTime = currentSchedule?.StartTime,
                    EndTime = currentSchedule?.EndTime,
                    SuggestedActionCode = "MOVE_TO_NEXT_AVAILABLE_SEAT",
                    SuggestedActionLabel = "Choose the next available seat"
                });
            }
        }

        return new SeatingValidationResponseDto
        {
            IsValid = blockers.Count == 0,
            Blockers = blockers,
            Warnings = warnings
        };
    }
}
