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
    public async Task<SeatAllocationDivisionsResponseDto> GetDivisionsForExamAsync(Guid examId, GetExamDivisionsInput input)
    {
        var exam = await GetScopedExamAsync(examId);

        var divisionIds = exam.ExamDivisions.Select(d => d.DivisionId).ToList();
        var divisions = await divisionRepository.GetListAsync(d =>
              divisionIds.Contains(d.Id) && d.StandardId == exam.StandardId);

        if (!string.IsNullOrWhiteSpace(input.Search))
        {
            var search = input.Search.ToLower();
            divisions = divisions.Where(d => d.Name.ToLower().Contains(search)).ToList();
        }

        divisions = divisions
            .OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(d => d.Id)
            .ToList();

        var totalCount = divisions.Count;
        var page = Math.Max(1, input.Page);
        var totalPages = (int) Math.Ceiling(totalCount / (double) input.PageSize);
        var paged = divisions.Skip((page - 1) * input.PageSize).Take(input.PageSize).ToList();

        return new SeatAllocationDivisionsResponseDto
        {
            ExamId = examId,
            Items = paged.Select(d => new DivisionLiteDto { Id = d.Id, Name = d.Name }).ToList(),
            TotalCount = totalCount,
            TotalPages = totalPages,
            PageSize = input.PageSize,
            CurrentPage = page
        };
    }

    public async Task<SeatAllocationDashboardResponseDto> GetSeatAllocationTableAsync(GetSeatAllocationTableInput input)
    {
        if (!CurrentUser.Id.HasValue)
            return new SeatAllocationDashboardResponseDto();

        var scope = await userScopeService.GetUserScopeAsync(CurrentUser.Id.Value);
        var examQuery = (await examRepository.GetQueryableAsync())
            .Where(e => e.StandardId == input.StandardId && e.Status == ExamStatus.Published);
        if (!(scope.IsAdmin || scope.HasTenantWideScope() || scope.StandardIds.Contains(input.StandardId) ||
              scope.WildcardDivisionStandardIds.Contains(input.StandardId)))
        {
            var allowedDivisionIds = scope.DivisionIds.ToList();
            var primaryTeacherSubjectIds = await GetCurrentPrimaryTeacherSubjectIdsAsync(input.StandardId);
            examQuery = examQuery.Where(exam =>
                (exam.ExamDivisions.Any() && exam.ExamDivisions.All(division =>
                    Enumerable.Contains(allowedDivisionIds, division.DivisionId))) ||
                (exam.ExamSubjects.Any() && exam.ExamSubjects.All(subject =>
                    Enumerable.Contains(primaryTeacherSubjectIds, subject.SubjectId))));
        }

        var roomAssignedFilter = input.IsRoomAssigned == true;
        if (roomAssignedFilter)
        {
            var allocationQuery = await seatAllocationRepository.GetQueryableAsync();
            examQuery = examQuery.Where(exam => allocationQuery.Any(allocation =>
                allocation.ExamId == exam.Id && allocation.IsRoomAssign));
        }

        // Preserve the CLR search rules and the identifier order used by the detailed query,
        // while loading session graphs and supporting data only for the requested page.
        var exams = await AsyncExecuter.ToListAsync(examQuery.OrderBy(exam => exam.Id)
            .Select(exam => new { exam.Id, exam.ExamName }));

        if (!string.IsNullOrWhiteSpace(input.Search))
        {
            var search = input.Search.ToLower();
            exams = exams.Where(e => e.ExamName.ToLower().Contains(search)).ToList();
        }

        var totalCount = exams.Count;
        var page = Math.Max(1, input.Page);
        var totalPages = (int)Math.Ceiling(totalCount / (double)input.PageSize);
        var candidateExamIds = exams.Skip((page - 1) * input.PageSize).Take(input.PageSize)
            .Select(exam => exam.Id).ToList();
        var allExamsWithDetails = await examRepository.GetListAsync(
            e => candidateExamIds.Contains(e.Id), includeDetails: true);
        var detailsById = allExamsWithDetails.ToDictionary(exam => exam.Id);
        allExamsWithDetails = candidateExamIds.Where(detailsById.ContainsKey).Select(id => detailsById[id]).ToList();

        var examIds = allExamsWithDetails.Select(e => e.Id).ToList();
        var examTypeIds = allExamsWithDetails.Select(e => e.ExamTypeId).Distinct().ToList();
        var examTypes = await AsyncExecuter.ToListAsync((await examTypeRepository.GetQueryableAsync())
            .Where(type => examTypeIds.Contains(type.Id)).Select(type => new { type.Id, type.Name }));
        var examTypesDict = examTypes.ToDictionary(t => t.Id);
        var subjectIds = allExamsWithDetails
            .SelectMany(exam => exam.ExamSubjects)
            .Select(subject => subject.SubjectId)
            .Distinct()
            .ToList();
        var subjects = await AsyncExecuter.ToListAsync((await subjectRepository.GetQueryableAsync())
            .Where(subject => subjectIds.Contains(subject.Id)).Select(subject => new { subject.Id, subject.Name }));
        var subjectNamesById = subjects.ToDictionary(subject => subject.Id, subject => subject.Name);

        var standardName = await AsyncExecuter.FirstOrDefaultAsync((await standardRepository.GetQueryableAsync())
            .Where(standard => standard.Id == input.StandardId).Select(standard => standard.Name));
        var allDivisionIds = allExamsWithDetails
            .SelectMany(exam => exam.ExamDivisions.Select(division => division.DivisionId)
                .Concat(exam.ExamSubjects
                    .SelectMany(subject => subject.RoomAssignments)
                    .Select(assignment => assignment.DivisionId)))
            .Distinct().ToList();
        var divisions = await AsyncExecuter.ToListAsync((await divisionRepository.GetQueryableAsync())
            .Where(division => allDivisionIds.Contains(division.Id)).Select(division => new { division.Id, division.Name }));
        var divisionsDict = divisions.ToDictionary(d => d.Id);

        var allocCounts = await seatAllocationRepository.GetListAsync(a => examIds.Contains(a.ExamId));
        var studentQuery = (await studentRepository.GetQueryableAsync()).Where(student =>
            student.Status == StudentLifeCycleStatusEnum.Enrolled && student.StandardId == input.StandardId && student.DivisionId.HasValue &&
            allDivisionIds.Contains(student.DivisionId.Value));
        var studentCounts = await AsyncExecuter.ToListAsync(studentQuery.GroupBy(student => student.DivisionId!.Value)
            .Select(group => new { DivisionId = group.Key, Count = group.Count() }));
        var studentCountByDivision = studentCounts.ToDictionary(row => row.DivisionId, row => row.Count);
        // Progress needs individual division membership only for students already allocated on this page.
        var allocatedStudentIds = allocCounts.Select(allocation => allocation.StudentId).Distinct().ToList();
        var allocatedStudentsInDivisions = await AsyncExecuter.ToListAsync(studentQuery
            .Where(student => allocatedStudentIds.Contains(student.Id))
            .Select(student => new { student.Id, student.DivisionId }));
        var studentDivisionById = allocatedStudentsInDivisions.ToDictionary(student => student.Id, student => student.DivisionId!.Value);

        // Session-level source data. The legacy exam summary is derived from these same rows so
        // old consumers remain compatible while the new inbox can render one truthful time slot.
        var plans = await seatingPlanRepository.GetListAsync(p => examIds.Contains(p.ExamId));
        var planIds = plans.Select(plan => plan.Id).ToList();
        var planSubjects = planIds.Count == 0
            ? []
            : await seatingPlanSubjectRepository.GetListAsync(subject => planIds.Contains(subject.SeatingPlanId));
        var subjectIdsByPlan = planSubjects
            .GroupBy(subject => subject.SeatingPlanId)
            .ToDictionary(
                group => group.Key,
                group => group.Select(subject => subject.ExamSubjectId).ToHashSet());
        var planCountByExam = plans.GroupBy(p => p.ExamId).ToDictionary(g => g.Key, g => g.Count());

        var configuredRoomIds = allExamsWithDetails
            .SelectMany(exam => exam.ExamSubjects)
            .SelectMany(subject => subject.RoomAssignments)
            .SelectMany(assignment => assignment.RoomIds);
        var selectedRoomIds = plans.SelectMany(plan => ParseGuidCsv(plan.RoomIdsCsv));
        var allRoomIds = configuredRoomIds.Concat(selectedRoomIds).Distinct().ToList();
        var rooms = allRoomIds.Count == 0
            ? []
            : await roomRepository.GetListAsync(room => allRoomIds.Contains(room.Id));
        var roomsById = rooms.ToDictionary(room => room.Id);

        // When IsRoomAssigned=true, restrict the exam list to only those with at least one
        // room-assigned allocation, and count only room-assigned allocations.
        var relevantAllocs = roomAssignedFilter
            ? allocCounts.Where(a => a.IsRoomAssign).ToList()
            : allocCounts;

        var allocationsByPlan = relevantAllocs
            .GroupBy(allocation => allocation.SeatingPlanId)
            .ToDictionary(group => group.Key, group => group.ToList());

        var items = allExamsWithDetails.Select(exam =>
        {
            examTypesDict.TryGetValue(exam.ExamTypeId, out var examType);
            var examDivisionIds = exam.ExamDivisions.Select(division => division.DivisionId)
                .Concat(exam.ExamSubjects
                    .SelectMany(subject => subject.RoomAssignments)
                    .Select(assignment => assignment.DivisionId))
                .Distinct()
                .ToList();
            var orderedExamDivisions = examDivisionIds
                .Where(divisionsDict.ContainsKey)
                .Select(divisionId => divisionsDict[divisionId])
                .OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(d => d.Id)
                .ToList();
            var divisionNames = orderedExamDivisions
                .Select(d => d.Name)
                .ToList();

            var examPlans = plans.Where(plan => plan.ExamId == exam.Id).ToList();
            var examSubjectsById = exam.ExamSubjects.ToDictionary(subject => subject.Id);
            var sessionSummaries = exam.ExamSubjects
                .GroupBy(ExamSeatingSchedule.BuildSessionKey)
                .OrderBy(group => group.Min(subject => subject.ExamDate ?? DateTime.MaxValue))
                .ThenBy(group => group.Min(subject => subject.StartTime ?? DateTime.MaxValue))
                .Select(group =>
                {
                    var sessionSubjects = group.ToList();
                    var sessionSubjectIds = sessionSubjects.Select(subject => subject.Id).ToHashSet();
                    var exactPlans = examPlans
                        .Where(plan => subjectIdsByPlan.TryGetValue(plan.Id, out var ids) &&
                            ids.SetEquals(sessionSubjectIds))
                        .OrderBy(plan => plan.ScopeType == SeatingPlanScopeType.AllSubjects ? 1 : 0)
                        .ThenBy(plan => plan.CreationTime)
                        .ToList();
                    var sessionPlan = exactPlans.FirstOrDefault();
                    var overlappingPlans = examPlans
                        .Where(plan => subjectIdsByPlan.TryGetValue(plan.Id, out var ids) &&
                            ExamSeatingSchedule.PlanSchedulesOverlap(sessionSubjectIds, ids, examSubjectsById))
                        .ToList();
                    var requiresMigration = exactPlans.Count > 1 || overlappingPlans.Any(plan =>
                        plan.Id != sessionPlan?.Id &&
                        (plan.ScopeType != SeatingPlanScopeType.AllSubjects ||
                         allocationsByPlan.GetValueOrDefault(plan.Id)?.Count > 0));

                    var sessionDivisionIds = sessionSubjects
                        .SelectMany(subject => subject.RoomAssignments)
                        .Select(assignment => assignment.DivisionId)
                        .Distinct()
                        .ToList();
                    if (sessionDivisionIds.Count == 0)
                        sessionDivisionIds = exam.ExamDivisions
                            .Select(division => division.DivisionId)
                            .Distinct()
                            .ToList();

                    var totalStudents = sessionDivisionIds
                        .Sum(divisionId => studentCountByDivision.GetValueOrDefault(divisionId, 0));
                    var planAllocations = sessionPlan == null
                        ? []
                        : allocationsByPlan.GetValueOrDefault(sessionPlan.Id) ?? [];
                    var allocatedStudents = planAllocations
                        .Select(allocation => allocation.StudentId)
                        .Distinct()
                        .Count();

                    var planRoomIds = sessionPlan == null
                        ? []
                        : ParseGuidCsv(sessionPlan.RoomIdsCsv).Distinct().ToList();
                    var sessionConfiguredRoomIds = sessionSubjects
                        .SelectMany(subject => subject.RoomAssignments)
                        .SelectMany(assignment => assignment.RoomIds)
                        .Distinct()
                        .ToList();
                    var capacityRoomIds = planRoomIds.Count > 0 ? planRoomIds : sessionConfiguredRoomIds;
                    var usableCapacity = capacityRoomIds
                        .Where(roomsById.ContainsKey)
                        .Sum(roomId => UsableCapacity(roomsById[roomId]));
                    var roomsUsed = planRoomIds.Count > 0
                        ? planRoomIds.Count
                        : planAllocations.Select(allocation => allocation.RoomId).Distinct().Count();
                    var hasCompleteSchedule = sessionSubjects.All(subject =>
                        subject.ExamDate.HasValue && subject.StartTime.HasValue && subject.EndTime.HasValue);
                    var blockingIssueCount = 0;
                    if (!hasCompleteSchedule) blockingIssueCount++;
                    if (totalStudents == 0) blockingIssueCount++;
                    if (sessionConfiguredRoomIds.Count == 0) blockingIssueCount++;
                    if (usableCapacity > 0 && usableCapacity < totalStudents) blockingIssueCount++;
                    if (requiresMigration) blockingIssueCount++;

                    var sessionStatus = sessionPlan == null
                        ? SeatingPlanStatus.NotStarted
                        : ComputeStatus(
                            totalStudents,
                            allocatedStudents,
                            sessionPlan.IsLocked,
                            sessionPlan.Status == SeatingPlanStatus.Published);
                    if (sessionStatus != SeatingPlanStatus.Published && blockingIssueCount > 0)
                        sessionStatus = SeatingPlanStatus.NeedsAttention;

                    var sessionDivisionProgress = sessionDivisionIds
                        .Where(divisionsDict.ContainsKey)
                        .Select(divisionId =>
                        {
                            var divisionTotal = studentCountByDivision.GetValueOrDefault(divisionId, 0);
                            var divisionAllocated = planAllocations
                                .Where(allocation =>
                                    studentDivisionById.GetValueOrDefault(allocation.StudentId) == divisionId)
                                .Select(allocation => allocation.StudentId)
                                .Distinct()
                                .Count();

                            return new SeatAllocationDivisionProgressDto
                            {
                                DivisionId = divisionId,
                                DivisionName = divisionsDict[divisionId].Name,
                                TotalStudents = divisionTotal,
                                AllocatedStudents = divisionAllocated,
                                PendingStudents = Math.Max(0, divisionTotal - divisionAllocated),
                                Progress = divisionTotal == 0
                                    ? 0
                                    : Math.Min(100, (int)Math.Round(divisionAllocated * 100d / divisionTotal))
                            };
                        })
                        .ToList();

                    return new SeatAllocationSessionSummaryDto
                    {
                        SessionKey = group.Key,
                        SeatingPlanId = sessionPlan?.Id,
                        SeatingPlanName = sessionPlan?.Name,
                        ExamDate = sessionSubjects.FirstOrDefault()?.ExamDate,
                        StartTime = sessionSubjects.FirstOrDefault()?.StartTime,
                        EndTime = sessionSubjects.FirstOrDefault()?.EndTime,
                        SubjectNames = sessionSubjects
                            .Select(subject => subjectNamesById.GetValueOrDefault(subject.SubjectId, string.Empty))
                            .Where(name => !string.IsNullOrWhiteSpace(name))
                            .Distinct(StringComparer.OrdinalIgnoreCase)
                            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                            .ToList(),
                        Divisions = sessionDivisionIds
                            .Where(divisionsDict.ContainsKey)
                            .Select(divisionId => divisionsDict[divisionId].Name)
                            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                            .ToList(),
                        DivisionProgress = sessionDivisionProgress,
                        TotalStudents = totalStudents,
                        AllocatedStudents = allocatedStudents,
                        PendingStudents = Math.Max(0, totalStudents - allocatedStudents),
                        RoomsUsed = roomsUsed,
                        UsableCapacity = usableCapacity,
                        EmptySeats = Math.Max(0, usableCapacity - allocatedStudents),
                        Utilization = usableCapacity == 0
                            ? 0
                            : (int)Math.Round(allocatedStudents / (double)usableCapacity * 100),
                        Status = (int)sessionStatus,
                        HasCompleteSchedule = hasCompleteSchedule,
                        CanPrepare = hasCompleteSchedule && totalStudents > 0 &&
                            sessionConfiguredRoomIds.Count > 0 && !requiresMigration,
                        RequiresMigration = requiresMigration,
                        BlockingIssueCount = blockingIssueCount
                    };
                })
                .ToList();

            // Keep the exam envelope backward compatible and free of double-counting when the
            // same student appears in multiple examination sessions. New clients use Sessions;
            // older clients still receive the unique exam-level totals here.
            var examAllocations = examPlans
                .SelectMany(plan => allocationsByPlan.GetValueOrDefault(plan.Id) ?? [])
                .ToList();
            var totalStudents = examDivisionIds
                .Sum(divisionId => studentCountByDivision.GetValueOrDefault(divisionId, 0));
            var allocated = examAllocations
                .Select(allocation => allocation.StudentId)
                .Distinct()
                .Count();
            var pending = Math.Max(0, totalStudents - allocated);
            var examPlanIds = examPlans.Select(plan => plan.Id).ToHashSet();
            var plannedSubjectIds = planSubjects
                .Where(subject => examPlanIds.Contains(subject.SeatingPlanId))
                .Select(subject => subject.ExamSubjectId)
                .Distinct()
                .ToHashSet();
            var hasDuplicateSubjectOwnership = planSubjects
                .Where(subject => examPlanIds.Contains(subject.SeatingPlanId))
                .GroupBy(subject => subject.ExamSubjectId)
                .Any(group => group.Select(subject => subject.SeatingPlanId).Distinct().Count() > 1);
            var hasIncompletePlannedSchedule = exam.ExamSubjects
                .Where(subject => plannedSubjectIds.Contains(subject.Id))
                .Any(subject => !subject.ExamDate.HasValue || !subject.StartTime.HasValue || !subject.EndTime.HasValue);
            var allSubjectsPlanned = exam.ExamSubjects.Count > 0 &&
                plannedSubjectIds.Count == exam.ExamSubjects.Count;
            var status = examPlans.Count == 0
                ? SeatingPlanStatus.NotStarted
                : hasDuplicateSubjectOwnership || hasIncompletePlannedSchedule
                    ? SeatingPlanStatus.NeedsAttention
                    : allSubjectsPlanned && examPlans.All(plan => plan.Status == SeatingPlanStatus.Published)
                        ? SeatingPlanStatus.Published
                        : allSubjectsPlanned && examPlans.All(plan =>
                            plan.Status is SeatingPlanStatus.Completed or SeatingPlanStatus.Published)
                            ? SeatingPlanStatus.Completed
                            : examAllocations.Count > 0 || plannedSubjectIds.Count > 0
                                ? SeatingPlanStatus.InProgress
                                : SeatingPlanStatus.NotStarted;
            var divisionProgress = orderedExamDivisions
                .Select(division =>
                {
                    var divisionTotal = studentCountByDivision.GetValueOrDefault(division.Id, 0);
                    var divisionAllocated = examAllocations
                        .Where(allocation =>
                            studentDivisionById.GetValueOrDefault(allocation.StudentId) == division.Id)
                        .Select(allocation => allocation.StudentId)
                        .Distinct()
                        .Count();
                    return new SeatAllocationDivisionProgressDto
                    {
                        DivisionId = division.Id,
                        DivisionName = division.Name,
                        TotalStudents = divisionTotal,
                        AllocatedStudents = divisionAllocated,
                        PendingStudents = Math.Max(0, divisionTotal - divisionAllocated),
                        Progress = divisionTotal == 0
                            ? 0
                            : Math.Min(100, (int)Math.Round(divisionAllocated * 100d / divisionTotal))
                    };
                })
                .ToList();

            return new SeatAllocationSummaryDto
            {
                ExamId = exam.Id,
                ExamName = exam.ExamName,
                ExamTypeName = examType?.Name ?? string.Empty,
                StandardName = standardName ?? string.Empty,
                Divisions = divisionNames,
                DivisionProgress = divisionProgress,
                TotalStudents = totalStudents,
                AllocatedStudents = allocated,
                PendingStudents = Math.Max(0, pending),
                RoomsUsed = examAllocations.Select(allocation => allocation.RoomId).Distinct().Count(),
                SeatingPlanCount = planCountByExam.GetValueOrDefault(exam.Id, 0),
                SubjectCount = exam.ExamSubjects.Count,
                PlannedSubjectCount = plannedSubjectIds.Count,
                SubjectNames = exam.ExamSubjects
                    .Select(subject => subjectNamesById.GetValueOrDefault(subject.SubjectId, string.Empty))
                    .Where(name => !string.IsNullOrWhiteSpace(name))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                    .ToList(),
                Sessions = sessionSummaries,
                Status = (int)status
            };
        }).ToList();

        return new SeatAllocationDashboardResponseDto
        {
            Items = items,
            TotalCount = totalCount,
            TotalPages = totalPages,
            PageSize = input.PageSize,
            CurrentPage = page
        };
    }

    public async Task<ExamRoomPagedResponseDto> GetRoomsForExamAndDivisionAsync(Guid examId, Guid divisionId, GetExamRoomsInput input)
    {
        var exam = await GetScopedExamAsync(examId);
        var plan = await ResolvePlanAsync(exam, input.SeatingPlanId);
        var planExamSubjectIds = (await GetPlanSubjectsAsync(plan.Id)).Select(s => s.ExamSubjectId).ToHashSet();

        // Collect room IDs assigned to this division for the subjects in this seating plan.
        var roomIds = exam.ExamSubjects
            .Where(s => planExamSubjectIds.Contains(s.Id))
            .SelectMany(s => s.RoomAssignments)
            .Where(ra => ra.DivisionId == divisionId)
            .SelectMany(ra => ra.RoomIds)
            .Distinct()
            .ToList();

        var rooms = roomIds.Count > 0
            ? await roomRepository.GetListAsync(r => roomIds.Contains(r.Id))
            : new List<Room>();

        if (!string.IsNullOrWhiteSpace(input.Search))
        {
            var search = input.Search.ToLower();
            rooms = rooms.Where(r => r.RoomName.ToLower().Contains(search)).ToList();
        }

        // Allocation counts per room for this exam
        var allocations = await seatAllocationRepository.GetListAsync(a =>
            a.ExamId == examId && a.SeatingPlanId == plan.Id && roomIds.Contains(a.RoomId));
        var allocByRoom = allocations.GroupBy(a => a.RoomId).ToDictionary(g => g.Key, g => g.Count());

        var totalCount = rooms.Count;
        var page = Math.Max(1, input.Page);
        var totalPages = (int) Math.Ceiling(totalCount / (double) input.PageSize);
        var paged = rooms.Skip((page - 1) * input.PageSize).Take(input.PageSize).ToList();

        var items = paged.Select(r =>
        {
            var capacity = RoomSeatingLayout.GetCapacity(r);
            var usableCapacity = UsableCapacity(r);
            var allocated = allocByRoom.GetValueOrDefault(r.Id, 0);
            return new ExamRoomDto
            {
                Id = r.Id,
                RoomName = r.RoomName,
                RoomNumber = r.RoomName,
                Capacity = capacity,
                AllocatedSeats = allocated,
                AvailableSeats = Math.Max(0, usableCapacity - allocated),
                IsAllocationCompleted = allocated >= usableCapacity
            };
        }).ToList();

        return new ExamRoomPagedResponseDto
        {
            Items = items,
            CurrentPage = page,
            PageSize = input.PageSize,
            TotalPages = totalPages,
            TotalCount = totalCount
        };
    }

    private async Task<List<ExamSeatAllocation>> GetOtherOverlappingPlanAllocationsAsync(
        Guid examId,
        Guid planId,
        IReadOnlyCollection<Guid> roomIds)
    {
        var exam = await GetScopedExamAsync(examId);
        var planSubjects = await GetPlanSubjectsAsync(planId);
        return await LoadOverlappingSeatAllocationsAsync(exam, planId, roomIds, planSubjects);
    }

    private sealed record SeatSaveContext(
        Dictionary<Guid, Room> Rooms,
        HashSet<Guid> AllowedRoomIds,
        HashSet<Guid> EligibleStudentIds,
        ILookup<Guid, ExamSeatAllocation> OverlappingAllocations);

    private async Task<SeatSaveContext> CreateSeatSaveContextAsync(
        Exam exam, ExamSeatingPlan plan, IReadOnlyCollection<Guid> roomIds)
    {
        var planSubjects = await GetPlanSubjectsAsync(plan.Id);
        var planSubjectIds = planSubjects.Select(subject => subject.ExamSubjectId).ToHashSet();
        var allowedRoomIds = ParseGuidCsv(plan.RoomIdsCsv).ToHashSet();
        allowedRoomIds.UnionWith(exam.ExamSubjects.Where(subject => planSubjectIds.Contains(subject.Id))
            .SelectMany(subject => subject.RoomAssignments).SelectMany(assignment => assignment.RoomIds));
        var rooms = await roomRepository.GetListAsync(room => Enumerable.Contains(roomIds, room.Id));
        var eligibleStudents = await GetEligibleStudentsForPlanAsync(exam, plan);
        var conflicts = await LoadOverlappingSeatAllocationsAsync(exam, plan.Id, roomIds, planSubjects);
        return new(rooms.ToDictionary(room => room.Id), allowedRoomIds,
            eligibleStudents.Select(student => student.Id).ToHashSet(), conflicts.ToLookup(allocation => allocation.RoomId));
    }

    private async Task<List<ExamSeatAllocation>> LoadOverlappingSeatAllocationsAsync(
        Exam exam, Guid planId, IReadOnlyCollection<Guid> roomIds,
        IReadOnlyCollection<ExamSeatingPlanSubject> planSubjects)
    {
        if (planSubjects.Count == 0 || roomIds.Count == 0) return [];
        var subjectIds = planSubjects.Select(subject => subject.ExamSubjectId).ToHashSet();
        var currentSubjects = exam.ExamSubjects.Where(subject => subjectIds.Contains(subject.Id) && subject.ExamDate.HasValue).ToList();
        var dates = currentSubjects.Select(subject => subject.ExamDate!.Value.Date).Distinct().ToArray();
        if (dates.Length == 0) return [];

        var firstDate = dates.Min();
        var afterLastDate = dates.Max().AddDays(1);
        // Keep the nullable date comparison in SQL and check exact schedule overlaps below.
        var candidates = await AsyncExecuter.ToListAsync((await examRepository.GetQueryableAsync())
            .SelectMany(candidate => candidate.ExamSubjects)
            .Where(subject => subject.ExamDate >= firstDate && subject.ExamDate < afterLastDate)
            .Select(subject => new { subject.Id, subject.ExamDate, subject.StartTime, subject.EndTime }));
        var overlappingSubjectIds = candidates.Where(other => currentSubjects.Any(current =>
                ExamSeatingSchedule.SubjectSchedulesOverlap(current.ExamDate, current.StartTime, current.EndTime,
                    other.ExamDate, other.StartTime, other.EndTime)))
            .Select(subject => subject.Id).ToArray();
        if (overlappingSubjectIds.Length == 0) return [];
        var overlappingPlanIds = await AsyncExecuter.ToListAsync((await seatingPlanSubjectRepository.GetQueryableAsync())
            .Where(subject => subject.SeatingPlanId != planId && Enumerable.Contains(overlappingSubjectIds, subject.ExamSubjectId))
            .Select(subject => subject.SeatingPlanId).Distinct());
        if (overlappingPlanIds.Count == 0)
            return [];

        return await seatAllocationRepository.GetListAsync(allocation =>
            roomIds.Contains(allocation.RoomId) &&
            overlappingPlanIds.Contains(allocation.SeatingPlanId));
    }
}
