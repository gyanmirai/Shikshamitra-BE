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
    private sealed record AllocSeat(int SeatNumber, int Row, int Column, bool IsDisabled);

    private static List<AllocSeat> BuildRoomSeats(Room room)
    {
        var disabled = ParseIntCsv(room.DisabledSeatNumbersCsv);
        disabled.UnionWith(ParseIntCsv(room.ReservedSeatNumbersCsv));
        return RoomSeatingLayout.GetSeats(room)
            .Select(seat => new AllocSeat(seat.SeatNumber, seat.Row, seat.Column, disabled.Contains(seat.SeatNumber)))
            .ToList();
    }

    private static List<AllocSeat> OrderSeats(List<AllocSeat> seats, string fillDirection) => fillDirection switch
    {
        "back-to-front" => seats.OrderByDescending(s => s.Row).ThenBy(s => s.Column).ToList(),
        "column-wise" => seats.OrderBy(s => s.Column).ThenBy(s => s.Row).ToList(),
        _ => seats.OrderBy(s => s.Row).ThenBy(s => s.Column).ToList()
    };

    /// <summary>
    /// Server-side port of the FE's utils/autoAllocate.ts adapter (spec §12). Computes a proposal
    /// without persisting anything — the caller must explicitly save the returned assignments via
    /// SaveSeatAllocationAsync per room, matching the "preview before apply" requirement (§12.3).
    /// Note: rank ordering and special-requirement priority currently fall back to roll-number /
    /// no-op respectively, since the Student entity does not yet carry a rank or special-requirement flag.
    /// </summary>
    public async Task<AutoAllocateResponseDto> AutoAllocatePreviewAsync(Guid examId, AutoAllocateRequestDto input)
    {
        var exam = await GetScopedExamAsync(examId);
        await ThrowIfExaminationSeatingPublishedAsync(examId);
        var plan = await ResolvePlanAsync(exam, input.SeatingPlanId);
        var planSubjects = await GetPlanSubjectsAsync(plan.Id);
        var planSubjectIds = planSubjects.Select(subject => subject.ExamSubjectId).ToHashSet();
        var examSubjects = exam.ExamSubjects.Where(subject => planSubjectIds.Contains(subject.Id)).ToList();
        var divisionRooms = GetAssignedRoomsByDivision(examSubjects);
        var eligibleStudents = await GetEligibleStudentsForPlanAsync(exam, plan, planSubjects);

        var excluded = input.ExcludedStudentIds.ToHashSet();
        var pending = eligibleStudents
            .Where(s => !excluded.Contains(s.Id))
            .ToList();

        var ordered = input.Strategy switch
        {
            "alphabetical" => pending.OrderBy(s => $"{s.FirstName} {s.LastName}").ToList(),
            "random" => pending.OrderBy(_ => Guid.NewGuid()).ToList(),
            "alternate-division" or "alternate-class" => pending
                .GroupBy(s => s.DivisionId ?? Guid.Empty)
                .SelectMany(g => g.Select((s, idx) => (s, idx)))
                .OrderBy(x => x.idx)
                .Select(x => x.s)
                .ToList(),
            _ => pending.OrderBy(s => s.RollNo ?? int.MaxValue).ToList()
        };

        if (input.SpecialRequirementPriority)
        {
            var priorityIds = ParseGuidCsv(plan.SpecialRequirementStudentIdsCsv).ToHashSet();
            if (priorityIds.Count > 0)
            {
                ordered = ordered.OrderByDescending(s => priorityIds.Contains(s.Id)).ToList();
            }
        }

        var roomRows = input.RoomIds.Count > 0
            ? await roomRepository.GetListAsync(r => input.RoomIds.Contains(r.Id))
            : new List<Room>();
        var roomsById = roomRows.ToDictionary(room => room.Id);
        var rooms = input.RoomIds.Distinct().Where(roomsById.ContainsKey).Select(id => roomsById[id]).ToList();
        var configuredRooms = divisionRooms.Values.SelectMany(ids => ids).ToHashSet();
        if (divisionRooms.Count > 0 && input.RoomIds.Any(id => !configuredRooms.Contains(id)))
            throw new UserFriendlyException("One or more selected rooms are not assigned to this seating plan's subjects.");
        var divisionIds = ordered
            .Where(student => student.DivisionId.HasValue)
            .Select(student => student.DivisionId!.Value)
            .Distinct()
            .ToList();
        var divisions = divisionIds.Count == 0
            ? []
            : await divisionRepository.GetListAsync(division => divisionIds.Contains(division.Id));
        var divisionNamesById = divisions.ToDictionary(division => division.Id, division => division.Name);

        var overlappingPlanOccupied = await GetOtherOverlappingPlanAllocationsAsync(
            examId,
            plan.Id,
            input.RoomIds);

        // Automatic mode rebuilds this plan's proposal from every eligible student. Existing
        // assignments owned by this plan are replaceable draft state; only seats belonging to
        // another overlapping plan must be treated as occupied.
        var occupiedSeatNumbersByRoom = overlappingPlanOccupied
            .GroupBy(a => a.RoomId)
            .ToDictionary(g => g.Key, g => g.Select(a => a.SeatNumber).ToHashSet());

        var usableSeatsByRoom = rooms.ToDictionary(room => room.Id, room =>
            OrderSeats(BuildRoomSeats(room), input.FillDirection)
                .Where(seat => !seat.IsDisabled &&
                    !(occupiedSeatNumbersByRoom.GetValueOrDefault(room.Id)?.Contains(seat.SeatNumber) ?? false))
                .ToList());
        var totalUsable = usableSeatsByRoom.Values.Sum(seats => seats.Count);
        var seatsByRoom = usableSeatsByRoom.ToDictionary(pair => pair.Key, pair =>
            new Queue<AllocSeat>(pair.Value.Where((_, index) => !input.LeaveGap || index % 2 == 0)));
        var studentsByRoom = AllocateStudentsToRooms(ordered,
            seatsByRoom.ToDictionary(pair => pair.Key, pair => pair.Value.Count),
            !input.MixDivisions && divisionRooms.Count > 0 ? divisionRooms : null);

        var proposed = new List<AutoAllocateProposedAssignmentDto>();
        foreach (var room in rooms)
        {
            foreach (var student in studentsByRoom[room.Id])
            {
                var seat = seatsByRoom[room.Id].Dequeue();
                proposed.Add(new AutoAllocateProposedAssignmentDto
                {
                    StudentId = student.Id,
                    StudentName = $"{student.FirstName} {student.LastName}".Trim(),
                    RollNo = student.RollNo,
                    DivisionId = student.DivisionId,
                    DivisionName = student.DivisionId.HasValue
                        ? divisionNamesById.GetValueOrDefault(student.DivisionId.Value)
                        : null,
                    RoomId = room.Id,
                    RoomName = room.RoomName,
                    SeatNumber = seat.SeatNumber,
                    BenchId = null
                });
            }
        }

        var proposedStudentIds = proposed.Select(assignment => assignment.StudentId).ToHashSet();
        var roomsUsed = proposed.Select(p => p.RoomId).Distinct().Count();

        return new AutoAllocateResponseDto
        {
            Assignments = proposed,
            UnallocatedStudentIds = ordered.Where(student => !proposedStudentIds.Contains(student.Id))
                .Select(student => student.Id).ToList(),
            TotalStudents = pending.Count,
            RoomsUsed = roomsUsed,
            EmptySeats = Math.Max(0, totalUsable - proposed.Count),
            UtilizationPercent = totalUsable == 0 ? 0 : (int) Math.Round(proposed.Count / (double) totalUsable * 100)
        };
    }

    [UnitOfWork(true)]
    public async Task<SeatingPlanDraftResponseDto> ApplyAutoAllocatePreviewAsync(
        Guid examId,
        ApplyAutoAllocatePreviewInputDto input)
    {
        await LockSeatingWritesAsync(examId);
        var exam = await GetScopedExamAsync(examId);
        await ThrowIfExaminationSeatingPublishedAsync(examId);
        var plan = await ResolvePlanAsync(exam, input.SeatingPlanId);
        await ReopenLegacyPlanDraftAsync(plan);

        var planSubjects = await GetPlanSubjectsAsync(plan.Id);
        var planSubjectIds = planSubjects
            .Select(row => row.ExamSubjectId)
            .ToHashSet();
        var divisionRooms = GetAssignedRoomsByDivision(exam.ExamSubjects
            .Where(subject => planSubjectIds.Contains(subject.Id)));
        var allowedRoomIds = divisionRooms.Values.SelectMany(roomIds => roomIds).ToHashSet();
        if (input.RoomIds.Any(roomId => !allowedRoomIds.Contains(roomId)) ||
            input.Assignments.Any(row => !input.RoomIds.Contains(row.RoomId)))
            throw new UserFriendlyException("The preview contains a room outside this session plan.");

        var rooms = await roomRepository.GetListAsync(room => input.RoomIds.Contains(room.Id));
        if (rooms.Count != input.RoomIds.Distinct().Count())
            throw new UserFriendlyException("One or more rooms in the preview no longer exist.");
        var seatsByRoom = rooms.ToDictionary(
            room => room.Id,
            room => BuildRoomSeats(room).ToDictionary(seat => seat.SeatNumber));

        var excludedStudentIds = input.ExcludedStudentIds.ToHashSet();
        var eligibleStudents = (await GetEligibleStudentsForPlanAsync(exam, plan, planSubjects))
            .Where(student => !excludedStudentIds.Contains(student.Id))
            .ToDictionary(student => student.Id);
        var eligibleStudentIds = eligibleStudents.Keys.ToHashSet();
        var proposedStudentIds = input.Assignments.Select(row => row.StudentId).ToHashSet();
        if (proposedStudentIds.Count != input.Assignments.Count)
            throw new UserFriendlyException("A student can appear only once in an allocation preview.");
        if (!proposedStudentIds.SetEquals(eligibleStudentIds))
            throw new UserFriendlyException("The automatic preview is incomplete or stale. Generate it again before applying.");
        if (divisionRooms.Count > 0 && UsesAssignedDivisionRooms(input.AllocationRulesJson) &&
            input.Assignments.Any(row => !(divisionRooms.GetValueOrDefault(
                eligibleStudents[row.StudentId].DivisionId ?? Guid.Empty)?.Contains(row.RoomId) ?? false)))
            throw new UserFriendlyException("The preview contains a room outside a student's assigned division. Generate it again before applying.");

        var proposedSeats = new HashSet<(Guid RoomId, int SeatNumber)>();
        foreach (var proposed in input.Assignments)
        {
            if (!seatsByRoom[proposed.RoomId].TryGetValue(proposed.SeatNumber, out var seat) || seat.IsDisabled)
                throw new UserFriendlyException("The preview contains a seat that is unavailable.");
            if (!proposedSeats.Add((proposed.RoomId, proposed.SeatNumber)))
                throw new UserFriendlyException("A room seat can appear only once in an allocation preview.");
        }

        var overlappingPlanAllocations = await GetOtherOverlappingPlanAllocationsAsync(
            examId,
            plan.Id,
            input.RoomIds);
        var externallyOccupiedSeats = overlappingPlanAllocations
            .Select(allocation => (allocation.RoomId, allocation.SeatNumber))
            .ToHashSet();
        if (proposedSeats.Overlaps(externallyOccupiedSeats))
            throw new UserFriendlyException("A seat in this preview was occupied after the preview was generated. Refresh and try again.");

        List<ExamSeatAllocation> existing;
        using (dataFilter.Disable<ISoftDelete>())
        {
            existing = await seatAllocationRepository.GetListAsync(allocation =>
                allocation.ExamId == examId && allocation.SeatingPlanId == plan.Id);
        }

        var existingByStudent = existing.ToDictionary(row => row.StudentId);
        var activeExisting = existing.Where(row => !row.IsDeleted).ToList();
        var proposalByStudent = input.Assignments.ToDictionary(row => row.StudentId);
        var alreadyMatchesProposal = activeExisting.Count == input.Assignments.Count &&
            activeExisting.All(current =>
                proposalByStudent.TryGetValue(current.StudentId, out var proposed) &&
                current.RoomId == proposed.RoomId &&
                current.SeatNumber == proposed.SeatNumber &&
                current.BenchId == NormalizeBenchId(proposed.BenchId) &&
                current.IsRoomAssign);

        if (!alreadyMatchesProposal)
        {
            // Release every historical seat key first. The plan has unique indexes for both
            // student and room/seat, so this two-phase move also supports swaps and restores of
            // soft-deleted draft rows without transient unique-key failures.
            for (var index = 0; index < existing.Count; index++)
            {
                var current = existing[index];
                current.Update(plan.Id, current.RoomId, int.MinValue + index, current.BenchId, current.IsRoomAssign);
            }

            if (existing.Count > 0)
            {
                using (dataFilter.Disable<ISoftDelete>())
                {
                    await seatAllocationRepository.UpdateManyAsync(existing, autoSave: true);
                }
            }

            var toDelete = activeExisting
                .Where(current => !proposedStudentIds.Contains(current.StudentId))
                .ToList();
            var toUpdate = new List<ExamSeatAllocation>();
            var toInsert = new List<ExamSeatAllocation>();

            foreach (var proposed in input.Assignments)
            {
                var benchId = NormalizeBenchId(proposed.BenchId);
                if (existingByStudent.TryGetValue(proposed.StudentId, out var current))
                {
                    current.IsDeleted = false;
                    current.Update(plan.Id, proposed.RoomId, proposed.SeatNumber, benchId, isRoomAssign: true);
                    toUpdate.Add(current);
                    continue;
                }

                toInsert.Add(new ExamSeatAllocation(
                    guidGenerator.Create(),
                    CurrentTenant.Id,
                    plan.Id,
                    examId,
                    proposed.StudentId,
                    proposed.RoomId,
                    proposed.SeatNumber,
                    benchId,
                    isRoomAssign: true));
            }

            if (toDelete.Count > 0)
                await seatAllocationRepository.DeleteManyAsync(toDelete, autoSave: false);
            if (toUpdate.Count > 0)
                await seatAllocationRepository.UpdateManyAsync(toUpdate, autoSave: false);
            if (toInsert.Count > 0)
                await seatAllocationRepository.InsertManyAsync(toInsert, autoSave: false);
            await CurrentUnitOfWork!.SaveChangesAsync();
        }

        return await SaveSeatingPlanDraftAsync(examId, input);
    }

    private static Guid? NormalizeBenchId(Guid? benchId) => benchId == Guid.Empty ? null : benchId;
}
