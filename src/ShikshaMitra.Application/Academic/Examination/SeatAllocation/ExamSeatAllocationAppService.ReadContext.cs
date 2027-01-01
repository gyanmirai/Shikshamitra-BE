using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Academic.Examination.Exams;
using ShikshaMitra.Students;
using ShikshaMitra.TenantSettings.RoomsManagement.Rooms;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Academic.Examination.SeatAllocation;

public partial class ExamSeatAllocationAppService
{
    private async Task<SeatingReadContext> LoadSeatingReadContextAsync(Exam exam,
        IReadOnlyList<ExamSeatingPlan>? plans = null,
        IReadOnlyList<ExamSeatingPlanSubject>? subjects = null,
        IReadOnlyList<ExamSeatAllocation>? allocations = null)
    {
        plans ??= await seatingPlanRepository.GetListAsync(plan => plan.ExamId == exam.Id);
        subjects ??= await seatingPlanSubjectRepository.GetListAsync(subject => subject.ExamId == exam.Id);
        allocations ??= await seatAllocationRepository.GetListAsync(allocation => allocation.ExamId == exam.Id);
        var (students, selections) = await LoadSeatingRosterAsync(exam, subjects);
        var roomIds = exam.ExamSubjects.SelectMany(subject => subject.RoomAssignments).SelectMany(assignment => assignment.RoomIds)
            .Concat(plans.SelectMany(plan => ParseGuidCsv(plan.RoomIdsCsv))).Distinct().ToList();
        var rooms = roomIds.Count == 0 ? new List<Room>() : await roomRepository.GetListAsync(room => roomIds.Contains(room.Id));
        return new SeatingReadContext(plans, subjects, allocations, students, selections, rooms);
    }

    private async Task<(List<SeatingStudentKey> Students, List<SeatingSelectionKey> Selections)> LoadSeatingRosterAsync(
        Exam exam, IReadOnlyList<ExamSeatingPlanSubject> subjects)
    {
        var divisionIds = exam.ExamDivisions.Select(division => division.DivisionId)
            .Concat(exam.ExamSubjects.SelectMany(subject => subject.RoomAssignments).Select(assignment => assignment.DivisionId))
            .Distinct().ToList();
        var students = await AsyncExecuter.ToListAsync((await studentRepository.GetQueryableAsync())
            .Where(student => student.Status == StudentLifeCycleStatusEnum.Enrolled && student.StandardId == exam.StandardId && student.DivisionId.HasValue && divisionIds.Contains(student.DivisionId.Value))
            .Select(student => new SeatingStudentKey(student.Id, student.DivisionId)));
        var studentIds = students.Select(student => student.Id).ToList();
        var subjectIds = subjects.Select(subject => subject.SubjectId).Distinct().ToList();
        var selections = await AsyncExecuter.ToListAsync((await studentElectiveSelectionRepository.GetQueryableAsync())
            .Where(selection => studentIds.Contains(selection.StudentId) && subjectIds.Contains(selection.SelectedSubjectId))
            .Select(selection => new SeatingSelectionKey(selection.StudentId, selection.SelectedSubjectId)));
        return (students, selections);
    }

    private async Task<ILookup<Guid, ExamSeatAllocation>> LoadExternalSeatConflictsAsync(Exam exam, SeatingReadContext context)
    {
        var roomIds = context.Allocations.Select(allocation => allocation.RoomId).Distinct().ToList();
        var currentSubjects = exam.ExamSubjects.Where(subject => subject.ExamDate.HasValue).ToDictionary(subject => subject.Id);
        if (roomIds.Count == 0 || currentSubjects.Count == 0)
            return Enumerable.Empty<ExamSeatAllocation>().ToLookup(allocation => allocation.SeatingPlanId);

        var firstDate = currentSubjects.Values.Min(subject => subject.ExamDate!.Value.Date);
        var endDate = currentSubjects.Values.Max(subject => subject.ExamDate!.Value.Date).AddDays(1);
        var candidateSubjects = await AsyncExecuter.ToListAsync((await examRepository.GetQueryableAsync())
            .Where(candidate => candidate.Id != exam.Id).SelectMany(candidate => candidate.ExamSubjects)
            .Where(subject => subject.ExamDate >= firstDate && subject.ExamDate < endDate)
            .Select(subject => new { subject.Id, subject.ExamDate, subject.StartTime, subject.EndTime }));
        var overlappingBySubject = currentSubjects.Values.ToDictionary(subject => subject.Id, subject => candidateSubjects
            .Where(candidate => ExamSeatingSchedule.SubjectSchedulesOverlap(subject.ExamDate, subject.StartTime, subject.EndTime,
                candidate.ExamDate, candidate.StartTime, candidate.EndTime)).Select(candidate => candidate.Id).ToHashSet());
        var overlappingSubjectIds = overlappingBySubject.Values.SelectMany(ids => ids).Distinct().ToList();
        if (overlappingSubjectIds.Count == 0)
            return Enumerable.Empty<ExamSeatAllocation>().ToLookup(allocation => allocation.SeatingPlanId);

        var externalPlans = await AsyncExecuter.ToListAsync((await seatingPlanSubjectRepository.GetQueryableAsync())
            .Where(subject => overlappingSubjectIds.Contains(subject.ExamSubjectId))
            .Select(subject => new { subject.SeatingPlanId, subject.ExamSubjectId }));
        var externalPlanIds = externalPlans.Select(subject => subject.SeatingPlanId).Distinct().ToList();
        var externalAllocations = await seatAllocationRepository.GetListAsync(allocation =>
            allocation.ExamId != exam.Id && roomIds.Contains(allocation.RoomId) && externalPlanIds.Contains(allocation.SeatingPlanId));
        var externalAllocationsByPlan = externalAllocations.ToLookup(allocation => allocation.SeatingPlanId);
        var externalPlansBySubject = externalPlans.ToLookup(subject => subject.ExamSubjectId, subject => subject.SeatingPlanId);
        var conflicts = new List<ExamSeatAllocation>();
        foreach (var planSubjects in context.Subjects.GroupBy(subject => subject.SeatingPlanId))
        {
            var externalIds = planSubjects.Where(subject => overlappingBySubject.ContainsKey(subject.ExamSubjectId))
                .SelectMany(subject => overlappingBySubject[subject.ExamSubjectId])
                .SelectMany(subjectId => externalPlansBySubject[subjectId]).Distinct();
            var occupied = externalIds.SelectMany(planId => externalAllocationsByPlan[planId])
                .Select(allocation => (allocation.RoomId, allocation.SeatNumber)).ToHashSet();
            conflicts.AddRange(context.Allocations.Where(allocation => allocation.SeatingPlanId == planSubjects.Key &&
                occupied.Contains((allocation.RoomId, allocation.SeatNumber))));
        }
        return conflicts.ToLookup(allocation => allocation.SeatingPlanId);
    }

    private static HashSet<Guid> GetEligibleStudentIds(Exam exam, ExamSeatingPlan plan, SeatingReadContext context)
    {
        var planSubjects = context.Subjects.Where(subject => subject.SeatingPlanId == plan.Id).ToList();
        return GetEligibleStudentIds(exam, plan, planSubjects, context.Students, context.Selections);
    }

    private static HashSet<Guid> GetEligibleStudentIds(Exam exam, ExamSeatingPlan plan,
        IEnumerable<ExamSeatingPlanSubject> planSubjects, IReadOnlyList<SeatingStudentKey> students,
        IReadOnlyList<SeatingSelectionKey> allSelections)
    {
        var examSubjectIds = planSubjects.Select(subject => subject.ExamSubjectId).ToHashSet();
        var divisionIds = exam.ExamSubjects.Where(subject => examSubjectIds.Contains(subject.Id))
            .SelectMany(subject => subject.RoomAssignments).Select(assignment => assignment.DivisionId).ToHashSet();
        if (divisionIds.Count == 0) divisionIds = exam.ExamDivisions.Select(division => division.DivisionId).ToHashSet();
        var excluded = ParseGuidCsv(plan.ExcludedStudentIdsCsv).ToHashSet();
        var candidates = students.Where(student => student.DivisionId.HasValue && divisionIds.Contains(student.DivisionId.Value) && !excluded.Contains(student.Id))
            .Select(student => student.Id).ToHashSet();
        var subjectIds = planSubjects.Select(subject => subject.SubjectId).Distinct().ToHashSet();
        if (subjectIds.Count == 0) return candidates;
        var selections = allSelections.Where(selection => candidates.Contains(selection.StudentId) && subjectIds.Contains(selection.SubjectId)).ToList();
        if (selections.Count == 0 || selections.Select(selection => selection.SubjectId).Distinct().Count() != subjectIds.Count) return candidates;
        var selected = selections.Select(selection => selection.StudentId).ToHashSet();
        return candidates.Where(selected.Contains).ToHashSet();
    }

    private sealed record SeatingStudentKey(Guid Id, Guid? DivisionId);
    private sealed record SeatingSelectionKey(Guid StudentId, Guid SubjectId);
    private sealed record SeatingReadContext(IReadOnlyList<ExamSeatingPlan> Plans,
        IReadOnlyList<ExamSeatingPlanSubject> Subjects, IReadOnlyList<ExamSeatAllocation> Allocations,
        IReadOnlyList<SeatingStudentKey> Students, IReadOnlyList<SeatingSelectionKey> Selections, IReadOnlyList<Room> Rooms);
}
