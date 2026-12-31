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
    public async Task<SeatLayoutResponseDto> GetSeatLayoutAsync(Guid examId, GetSeatLayoutInput input)
    {
        var exam = await GetScopedExamAsync(examId);
        var plan = await ResolvePlanAsync(exam, input.SeatingPlanId);
        var room = await roomRepository.FindAsync(input.RoomId)
            ?? throw new UserFriendlyException("Room not found.");

        var totalSeats = RoomSeatingLayout.GetCapacity(room);

        // Allocations owned by the plan being viewed.
        var internalAllocations = await seatAllocationRepository.GetListAsync(a =>
            a.ExamId == examId &&
            a.SeatingPlanId == plan.Id &&
            a.RoomId == input.RoomId);

        // Seats held by any other plan whose subject schedule overlaps this plan. This includes
        // sibling plans in the same exam as well as plans belonging to another exam.
        var overlappingPlanAllocations = await GetOtherOverlappingPlanAllocationsAsync(
            examId,
            plan.Id,
            [input.RoomId]);

        var allAllocations = internalAllocations.Concat(overlappingPlanAllocations).ToList();

        // Students lookup
        var studentIds = allAllocations.Select(a => a.StudentId).Distinct().ToList();
        var students = studentIds.Count > 0
            ? await studentRepository.GetListAsync(s => studentIds.Contains(s.Id))
            : new List<Student>();
        var studentsDict = students.ToDictionary(s => s.Id);

        // Standard lookup for each student
        var standardIds = students.Where(s => s.StandardId.HasValue).Select(s => s.StandardId!.Value).Distinct().ToList();
        var standards = standardIds.Count > 0
            ? await standardRepository.GetListAsync(s => standardIds.Contains(s.Id))
            : new List<Standard>();
        var standardsDict = standards.ToDictionary(s => s.Id);

        // Include plan and subject context in every occupied seat. The manual editor uses this
        // to explain why a seat is unavailable, and the published view uses it to label a merged
        // room containing students from multiple simultaneous plans.
        var allocationPlanIds = allAllocations
            .Select(allocation => allocation.SeatingPlanId)
            .Distinct()
            .ToList();
        var allocationPlans = allocationPlanIds.Count == 0
            ? []
            : await seatingPlanRepository.GetListAsync(candidate =>
                allocationPlanIds.Contains(candidate.Id));
        var allocationPlanNamesById = allocationPlans.ToDictionary(
            candidate => candidate.Id,
            candidate => candidate.Name);
        var allocationPlanSubjects = allocationPlanIds.Count == 0
            ? []
            : await seatingPlanSubjectRepository.GetListAsync(subject =>
                allocationPlanIds.Contains(subject.SeatingPlanId));
        var allocationSubjectIds = allocationPlanSubjects
            .Select(subject => subject.SubjectId)
            .Distinct()
            .ToList();
        var allocationSubjects = allocationSubjectIds.Count == 0
            ? []
            : await subjectRepository.GetListAsync(subject =>
                allocationSubjectIds.Contains(subject.Id));
        var allocationSubjectNamesById = allocationSubjects.ToDictionary(
            subject => subject.Id,
            subject => subject.Name);
        var allocationSubjectNamesByPlanId = allocationPlanSubjects
            .GroupBy(subject => subject.SeatingPlanId)
            .ToDictionary(
                group => group.Key,
                group => group
                    .Select(subject => allocationSubjectNamesById.GetValueOrDefault(subject.SubjectId))
                    .Where(name => !string.IsNullOrWhiteSpace(name))
                    .Cast<string>()
                    .Distinct()
                    .OrderBy(name => name)
                    .ToList());

        // Build one item per physical seat. Current-plan allocations were concatenated first,
        // so they remain visible if legacy/inconsistent data contains a duplicate seat; grouping
        // also prevents that old data from turning this read-only endpoint into a 500 response.
        var allocBySeats = allAllocations
            .GroupBy(a => a.SeatNumber)
            .ToDictionary(g => g.Key, g => g.First());
        var allItems = new List<SeatLayoutItemDto>();

        for (var seat = 1; seat <= totalSeats; seat++)
        {
            allocBySeats.TryGetValue(seat, out var alloc);
            Student? student = alloc != null && studentsDict.TryGetValue(alloc.StudentId, out var s)
                ? s
                : null;
            var isExternalExamOccupied = alloc != null && alloc.ExamId != examId;
            var isOtherPlanOccupied = alloc != null && alloc.SeatingPlanId != plan.Id;
            var stdName = student?.StandardId != null && standardsDict.TryGetValue(student.StandardId!.Value, out var std)
                ? std.Name : string.Empty;
            var studentName = student == null
                ? null
                : $"{student.FirstName} {student.MiddleName} {student.LastName}"
                    .Replace("  ", " ")
                    .Trim();

            allItems.Add(new SeatLayoutItemDto
            {
                SeatNumber = seat,
                StudentId = alloc?.StudentId,
                StudentName = isExternalExamOccupied ? "Blocked (Other Exam)" : studentName,
                StandardName = isExternalExamOccupied ? "Reserved" : stdName,
                RollNo = isExternalExamOccupied ? null : student?.RollNo,
                RoomNumber = room.RoomName,
                IsRoomAssign = alloc?.IsRoomAssign ?? false,
                BenchId = alloc?.BenchId,
                IsExternalExamOccupied = isExternalExamOccupied,
                IsOtherPlanOccupied = isOtherPlanOccupied,
                SeatingPlanId = alloc?.SeatingPlanId,
                SeatingPlanName = alloc == null
                    ? null
                    : allocationPlanNamesById.GetValueOrDefault(alloc.SeatingPlanId),
                SubjectNames = alloc == null
                    ? []
                    : allocationSubjectNamesByPlanId.GetValueOrDefault(alloc.SeatingPlanId) ?? []
            });
        }

        // Apply search
        if (!string.IsNullOrWhiteSpace(input.Search))
        {
            var search = input.Search.ToLower();
            allItems = allItems.Where(i =>
                (i.StudentName?.ToLower().Contains(search) ?? false) ||
                (i.StandardName?.ToLower().Contains(search) ?? false)).ToList();
        }

        var totalCount = allItems.Count;
        var totalPages = (int) Math.Ceiling(totalCount / (double) input.PageSize);
        var page = Math.Max(1, input.Page);
        var pagedItems = allItems.Skip((page - 1) * input.PageSize).Take(input.PageSize).ToList();

        return new SeatLayoutResponseDto
        {
            RoomId = input.RoomId,
            Room = ObjectMapper.Map<Room, RoomDto>(room),
            TotalSeats = totalSeats,
            AllocatedCount = allocBySeats.Count,
            Items = pagedItems,
            TotalCount = totalCount,
            TotalPages = totalPages,
            PageSize = input.PageSize,
            CurrentPage = page
        };
    }

    public async Task<SeatStudentPagedResponseDto> GetStudentsForDivisionAsync(Guid examId, Guid divisionId, GetSeatStudentsInput input)
    {
        var exam = await GetScopedExamAsync(examId);
        var plan = await ResolvePlanAsync(exam, input.SeatingPlanId);

        var studentsQuery = await studentRepository.GetQueryableAsync();
        var query = studentsQuery.Where(s => s.Status == StudentLifeCycleStatusEnum.Enrolled && s.DivisionId == divisionId && s.StandardId == exam.StandardId);

        if (plan.ScopeType == SeatingPlanScopeType.SingleSubject)
        {
            var subjectIds = (await GetPlanSubjectsAsync(plan.Id)).Select(s => s.SubjectId).Distinct().ToList();
            if (subjectIds.Count == 1)
            {
                var selections = (await studentElectiveSelectionRepository.GetQueryableAsync())
                    .Where(selection => selection.SelectedSubjectId == subjectIds[0]);
                // Preserve the legacy core-subject fallback when no selections exist anywhere in the tenant.
                if (await AsyncExecuter.AnyAsync(selections))
                    query = query.Where(student => selections.Any(selection => selection.StudentId == student.Id));
            }
        }

        if (!string.IsNullOrWhiteSpace(input.Search))
        {
            var search = input.Search.ToLower();
            query = query.Where(s =>
                (s.FirstName != null && s.FirstName.ToLower().Contains(search)) ||
                (s.LastName != null && s.LastName.ToLower().Contains(search)));
        }

        var totalCount = await AsyncExecuter.CountAsync(query);
        var page = Math.Max(1, input.Page);
        var totalPages = (int) Math.Ceiling(totalCount / (double) input.PageSize);
        var students = await AsyncExecuter.ToListAsync(query
            .Skip(Math.Max(0, (page - 1) * input.PageSize))
            .Take(Math.Max(0, input.PageSize))
            .Select(student => new
            {
                student.Id,
                student.StandardId,
                student.FirstName,
                student.MiddleName,
                student.LastName,
                student.RollNo
            }));

        // Check which students already have seat allocations for this exam
        var studentIds = students.Select(s => s.Id).ToList();
        var allocations = await seatAllocationRepository.GetListAsync(a =>
            a.ExamId == examId && a.SeatingPlanId == plan.Id && studentIds.Contains(a.StudentId));
        var allocatedSet = allocations.ToDictionary(a => a.StudentId);

        // Standard name lookup
        var standardIds = students.Where(s => s.StandardId.HasValue).Select(s => s.StandardId!.Value).Distinct().ToList();
        var standards = standardIds.Count > 0
            ? await standardRepository.GetListAsync(s => standardIds.Contains(s.Id))
            : new List<Standard>();
        var standardsDict = standards.ToDictionary(s => s.Id);

        var items = students.Select(s =>
        {
            allocatedSet.TryGetValue(s.Id, out var alloc);
            var stdName = s.StandardId != null && standardsDict.TryGetValue(s.StandardId!.Value, out var std)
                ? std.Name : string.Empty;
            return new SeatStudentDto
            {
                StudentId = s.Id,
                StudentName = $"{s.FirstName} {s.MiddleName} {s.LastName}".Replace("  ", " ").Trim(),
                StandardName = stdName,
                RollNo = s.RollNo ?? 0,
                SeatNumber = alloc?.SeatNumber ?? 0,
                IsSeatAllocate = alloc != null
            };
        }).ToList();

        return new SeatStudentPagedResponseDto
        {
            Items = items,
            PageNumber = page,
            PageSize = input.PageSize,
            TotalPages = totalPages,
            TotalCount = totalCount
        };
    }

    [UnitOfWork(true)]
    public virtual async Task<SaveSeatAllocationResponseDto> SaveSeatAllocationAsync(Guid examId, SaveSeatAllocationRequestDto input)
    {
        await LockSeatingWritesAsync(examId);
        var exam = await GetScopedExamAsync(examId);
        await ThrowIfExaminationSeatingPublishedAsync(examId);
        var plan = await ResolvePlanAsync(exam, input.SeatingPlanId);
        await ReopenLegacyPlanDraftAsync(plan);
        var context = await CreateSeatSaveContextAsync(exam, plan, [input.RoomId]);
        await ValidateSeatAllocationAsync(input, context);
        return await SaveSeatAllocationCoreAsync(examId, plan, input);
    }

    private async Task ValidateSeatAllocationAsync(SaveSeatAllocationRequestDto input, SeatSaveContext context)
    {
        if (!context.Rooms.TryGetValue(input.RoomId, out var room))
            throw new UserFriendlyException("Room not found.");
        if (!context.AllowedRoomIds.Contains(room.Id))
            throw new UserFriendlyException("The selected room is not available for this seating plan.");

        if (input.Students.Any(s => !context.EligibleStudentIds.Contains(s.StudentId)))
            throw new UserFriendlyException("One or more students are not eligible for this seating plan.");

        var disabledSeats = ParseIntCsv(room.DisabledSeatNumbersCsv);
        var reservedSeats = ParseIntCsv(room.ReservedSeatNumbersCsv);
        var totalSeats = RoomSeatingLayout.GetCapacity(room);
        if (input.Students.Any(s =>
            s.SeatNumber > totalSeats ||
            disabledSeats.Contains(s.SeatNumber) ||
            reservedSeats.Contains(s.SeatNumber)))
            throw new UserFriendlyException("One or more selected seats are outside the room layout or unavailable.");

        var incomingSeatNumbers = input.Students.Select(student => student.SeatNumber).ToHashSet();
        var conflictingAllocation = context.OverlappingAllocations[input.RoomId].FirstOrDefault(allocation =>
            incomingSeatNumbers.Contains(allocation.SeatNumber));
        if (conflictingAllocation != null)
        {
            var relatedPlan = await seatingPlanRepository.FindAsync(conflictingAllocation.SeatingPlanId);
            throw new UserFriendlyException(
                $"{room.RoomName} seat {conflictingAllocation.SeatNumber} is already used by {relatedPlan?.Name ?? "another seating plan"} at the same examination time. Choose another seat.")
            {
                Code = "ROOM_SEAT_TIME_CONFLICT"
            };
        }
    }

    private async Task<SaveSeatAllocationResponseDto> SaveSeatAllocationCoreAsync(
        Guid examId, ExamSeatingPlan plan, SaveSeatAllocationRequestDto input)
    {
        var incomingStudentIds = input.Students.Select(s => s.StudentId).ToHashSet();

        // Load by studentId (not roomId) to respect the unique index on {ExamId, StudentId}.
        // Disable the soft-delete filter so previously-deleted allocations are visible —
        // otherwise a soft-deleted row is hidden, the code tries to INSERT, and the
        // the unique seating-plan/student constraint fires.
        List<ExamSeatAllocation> existingForStudents;
        using (dataFilter.Disable<ISoftDelete>())
        {
            existingForStudents = await seatAllocationRepository.GetListAsync(a =>
                a.ExamId == examId && a.SeatingPlanId == plan.Id && incomingStudentIds.Contains(a.StudentId));
        }
        var existingByStudent = existingForStudents.ToDictionary(a => a.StudentId);

        // Separately load the room-scoped list to find seats that should be cleared
        // (students removed from this room by the current submission).
        var existingInRoom = await seatAllocationRepository.GetListAsync(a =>
            a.ExamId == examId && a.SeatingPlanId == plan.Id && a.RoomId == input.RoomId);

        var toInsert = new List<ExamSeatAllocation>();
        var toUpdate = new List<ExamSeatAllocation>();

        foreach (var student in input.Students)
        {
            // Normalise Guid.Empty → null so bench FK constraints are not violated
            var benchId = student.BenchId == Guid.Empty ? null : student.BenchId;

            if (existingByStudent.TryGetValue(student.StudentId, out var existing))
            {
                // Restore soft-deleted record if needed before updating
                if (existing.IsDeleted)
                    existing.IsDeleted = false;
                existing.Update(plan.Id, input.RoomId, student.SeatNumber, benchId, student.IsRoomAssign);
                toUpdate.Add(existing);
            }
            else
            {
                toInsert.Add(new ExamSeatAllocation(
                    guidGenerator.Create(),
                    CurrentTenant.Id,
                    plan.Id,
                    examId,
                    student.StudentId,
                    input.RoomId,
                    student.SeatNumber,
                    benchId,
                    student.IsRoomAssign));
            }
        }

        // Delete seats in this room whose students are no longer in the submission
        var toDelete = existingInRoom
            .Where(a => !incomingStudentIds.Contains(a.StudentId))
            .ToList();

        if (toInsert.Count > 0)
            await seatAllocationRepository.InsertManyAsync(toInsert, autoSave: true);
        if (toUpdate.Count > 0)
            await seatAllocationRepository.UpdateManyAsync(toUpdate, autoSave: true);
        if (toDelete.Count > 0)
            await seatAllocationRepository.DeleteManyAsync(toDelete, autoSave: true);

        return new SaveSeatAllocationResponseDto
        {
            ExamId = examId,
            RoomId = input.RoomId,
            SavedCount = toInsert.Count + toUpdate.Count
        };
    }
}
