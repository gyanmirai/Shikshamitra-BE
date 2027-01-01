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

[RemoteService(false)]
public partial class ExamSeatAllocationAppService(
    IRepository<ExamSeatAllocation, Guid> seatAllocationRepository,
    IRepository<ExamSeatingPlan, Guid> seatingPlanRepository,
    IRepository<ExamSeatingPlanSubject, Guid> seatingPlanSubjectRepository,
    IRepository<ExamSeatingPublication, Guid> seatingPublicationRepository,
    IRepository<SeatingPlanAuditLog, Guid> auditLogRepository,
    IRepository<Exam, Guid> examRepository,
    IRepository<Student, Guid> studentRepository,
    IRepository<StudentElectiveSelection, Guid> studentElectiveSelectionRepository,
    IRepository<Room, Guid> roomRepository,
    IRepository<Division, Guid> divisionRepository,
    IRepository<Standard, Guid> standardRepository,
    IRepository<ExamType, Guid> examTypeRepository,
    IRepository<Subject, Guid> subjectRepository,
    IRepository<AssignedSubject, Guid> assignedSubjectRepository,
    IRepository<Employee, Guid> employeeRepository,
    IGuidGenerator guidGenerator,
    IDataFilter dataFilter,
    IPdfService pdfService,
    IExcelService excelService,
    ISeatingPlanNotifier seatingPlanNotifier,
    IUserScopeService userScopeService
) : ApplicationService, IExamSeatAllocationAppService
{
    private async Task<ExamSeatingPublication?> FindSeatingPublicationAsync(Guid examId) =>
        await seatingPublicationRepository.FindAsync(publication => publication.ExamId == examId);

    private async Task ThrowIfExaminationSeatingPublishedAsync(Guid examId)
    {
        if (await FindSeatingPublicationAsync(examId) != null)
            throw new UserFriendlyException("Published examination seating is read-only. Create a new examination revision for corrections.")
            {
                Code = "EXAMINATION_SEATING_PUBLISHED"
            };
    }

    private async Task ReopenLegacyPlanDraftAsync(ExamSeatingPlan plan)
    {
        if (!plan.IsLocked && plan.Status != SeatingPlanStatus.Published)
            return;

        plan.ReopenDraft();
        await seatingPlanRepository.UpdateAsync(plan, autoSave: true);
    }

    internal async Task<Exam> GetScopedExamAsync(Guid examId)
    {
        var exam = await examRepository.GetAsync(examId, includeDetails: true);
        if (!CurrentUser.Id.HasValue)
        {
            throw new AbpAuthorizationException("An authenticated user is required to manage examination seating.");
        }

        var scope = await userScopeService.GetUserScopeAsync(CurrentUser.Id.Value);
        var divisions = exam.ExamDivisions.Select(division => division.DivisionId).ToArray();
        if (await LazyServiceProvider.LazyGetRequiredService<ExamDivisionScopeAccess>().CoversAsync(exam.StandardId, divisions, scope)
            || await CurrentUserIsPrimaryTeacherForAllExamSubjectsAsync(exam))
        {
            return exam;
        }

        throw new AbpAuthorizationException("You are not authorized to manage seating for this examination.");
    }

    private async Task<List<Guid>> GetCurrentPrimaryTeacherSubjectIdsAsync(Guid standardId)
    {
        if (!CurrentUser.Id.HasValue)
        {
            return [];
        }

        var currentEmployee = await employeeRepository.FirstOrDefaultAsync(
            employee => employee.UserId == CurrentUser.Id.Value);
        if (currentEmployee == null)
        {
            return [];
        }

        var assignmentsWithTeachers = await assignedSubjectRepository.WithDetailsAsync(
            assignment => assignment.Teachers);
        return await AsyncExecuter.ToListAsync(assignmentsWithTeachers
            .Where(assignment =>
                assignment.StandardId == standardId &&
                assignment.Status == SubjectStatus.Published &&
                assignment.Teachers.Any(teacher =>
                    teacher.TeacherType == SubjectTeacherType.Primary &&
                    teacher.TeacherId == currentEmployee.Id))
            .Select(assignment => assignment.SubjectId)
            .Distinct());
    }

    private async Task<bool> CurrentUserIsPrimaryTeacherForAllExamSubjectsAsync(Exam exam)
    {
        var examSubjectIds = exam.ExamSubjects.Select(subject => subject.SubjectId).ToHashSet();
        if (examSubjectIds.Count == 0)
        {
            return false;
        }

        var primaryTeacherSubjectIds = await GetCurrentPrimaryTeacherSubjectIdsAsync(exam.StandardId);
        return examSubjectIds.IsSubsetOf(primaryTeacherSubjectIds);
    }

    /// <summary>
    /// Single source of truth for total/allocated/pending counts for one exam — used by both
    /// the dashboard list (<see cref="GetSeatAllocationTableAsync"/>) and the seating-plan draft
    /// endpoint, so the two screens can never disagree (master spec §5).
    /// </summary>
    private async Task<(int total, int allocated)> ComputeCountsAsync(Exam exam, Guid? seatingPlanId = null)
    {
        var studentsInDivisions = seatingPlanId.HasValue
            ? await GetEligibleStudentsForPlanAsync(exam, await seatingPlanRepository.GetAsync(seatingPlanId.Value))
            : await GetEligibleStudentsForExamAsync(exam);
        var total = studentsInDivisions.Count;

        var allocated = seatingPlanId.HasValue
            ? await seatAllocationRepository.CountAsync(a => a.ExamId == exam.Id && a.SeatingPlanId == seatingPlanId.Value)
            : await seatAllocationRepository.CountAsync(a => a.ExamId == exam.Id);

        return (total, allocated);
    }

    private async Task<List<SeatingRosterStudent>> GetEligibleStudentsForPlanAsync(
        Exam exam, ExamSeatingPlan plan, List<ExamSeatingPlanSubject>? planSubjects = null)
    {
        planSubjects ??= await GetPlanSubjectsAsync(plan.Id);
        var planSubjectIds = planSubjects.Select(s => s.ExamSubjectId).ToHashSet();
        var divisionIds = exam.ExamSubjects
            .Where(s => planSubjectIds.Contains(s.Id))
            .SelectMany(s => s.RoomAssignments)
            .Select(a => a.DivisionId)
            .ToHashSet();

        // Preserve compatibility with old drafts that have no subject room metadata.
        if (divisionIds.Count == 0)
            divisionIds = exam.ExamDivisions.Select(d => d.DivisionId).ToHashSet();

        var students = await LoadEligibleRosterAsync(exam.StandardId, divisionIds);
        return await FilterSubjectWiseStudentsAsync(plan, students, planSubjects);
    }

    private async Task<List<SeatingRosterStudent>> GetEligibleStudentsForExamAsync(Exam exam)
    {
        var divisionIds = exam.ExamDivisions.Select(d => d.DivisionId).ToHashSet();
        return await LoadEligibleRosterAsync(exam.StandardId, divisionIds);
    }

    private async Task<List<SeatingRosterStudent>> LoadEligibleRosterAsync(Guid standardId, HashSet<Guid> divisionIds)
    {
        if (divisionIds.Count == 0)
            return [];

        return await AsyncExecuter.ToListAsync((await studentRepository.GetQueryableAsync())
            .Where(student => student.Status == StudentLifeCycleStatusEnum.Enrolled && student.StandardId == standardId &&
                student.DivisionId.HasValue && divisionIds.Contains(student.DivisionId.Value))
            .Select(student => new SeatingRosterStudent(student.Id, student.DivisionId, student.FirstName, student.LastName, student.RollNo)));
    }

    private sealed record SeatingRosterStudent(Guid Id, Guid? DivisionId, string? FirstName, string? LastName, int? RollNo);

    private async Task<List<SeatingRosterStudent>> FilterSubjectWiseStudentsAsync(
        ExamSeatingPlan plan,
        List<SeatingRosterStudent> candidates,
        List<ExamSeatingPlanSubject> planSubjects)
    {
        var excludedIds = ParseGuidCsv(plan.ExcludedStudentIdsCsv).ToHashSet();
        candidates = candidates.Where(s => !excludedIds.Contains(s.Id)).ToList();
        var subjectIds = planSubjects.Select(s => s.SubjectId).Distinct().ToList();
        if (subjectIds.Count == 0)
            return candidates;

        var candidateIds = candidates.Select(s => s.Id).ToHashSet();
        var selections = await studentElectiveSelectionRepository.GetListAsync(s =>
            subjectIds.Contains(s.SelectedSubjectId) && candidateIds.Contains(s.StudentId));

        // Core subjects have no elective-selection rows. If any selected subject is core,
        // retaining all candidates is safer than excluding valid core-subject students.
        var selectedSubjectIds = selections.Select(s => s.SelectedSubjectId).ToHashSet();
        if (selections.Count == 0 || selectedSubjectIds.Count != subjectIds.Count)
            return candidates;

        var selectedIds = selections.Select(s => s.StudentId).ToHashSet();
        return candidates.Where(s => selectedIds.Contains(s.Id)).ToList();
    }

    private static SeatingPlanStatus ComputeStatus(int total, int allocated, bool isLocked, bool isPublished)
    {
        if (isPublished) return SeatingPlanStatus.Published;
        if (isLocked) return SeatingPlanStatus.Completed;
        if (allocated == 0) return SeatingPlanStatus.NotStarted;
        if (allocated < total) return SeatingPlanStatus.InProgress;
        return SeatingPlanStatus.Ready;
    }

    private async Task<ExamSeatingPlan> EnsureDefaultPlanAsync(Exam exam)
    {
        var plan = await seatingPlanRepository.FindAsync(p =>
            p.ExamId == exam.Id && p.ScopeType == SeatingPlanScopeType.AllSubjects);
        if (plan != null)
        {
            if (await FindSeatingPublicationAsync(exam.Id) == null)
            {
                await ReopenLegacyPlanDraftAsync(plan);
                await EnsurePlanSubjectsAsync(exam, plan, exam.ExamSubjects.Select(s => s.Id).ToList());
            }
            return plan;
        }

        await ThrowIfExaminationSeatingPublishedAsync(exam.Id);

        plan = new ExamSeatingPlan(
            guidGenerator.Create(),
            CurrentTenant.Id,
            exam.Id,
            "All Subjects",
            SeatingPlanScopeType.AllSubjects);
        await seatingPlanRepository.InsertAsync(plan, autoSave: true);
        await EnsurePlanSubjectsAsync(exam, plan, exam.ExamSubjects.Select(s => s.Id).ToList());
        return plan;
    }

    private async Task<ExamSeatingPlan> ResolvePlanAsync(Exam exam, Guid? seatingPlanId)
    {
        if (!seatingPlanId.HasValue)
            return await EnsureDefaultPlanAsync(exam);

        return await seatingPlanRepository.FindAsync(p => p.ExamId == exam.Id && p.Id == seatingPlanId.Value)
            ?? throw new UserFriendlyException("Seating plan not found for this exam.");
    }

    private async Task EnsurePlanSubjectsAsync(Exam exam, ExamSeatingPlan plan, List<Guid> examSubjectIds)
    {
        var validById = exam.ExamSubjects.ToDictionary(s => s.Id);
        var normalizedIds = examSubjectIds.Where(validById.ContainsKey).Distinct().ToList();
        if (normalizedIds.Count == 0)
            throw new UserFriendlyException("Select at least one subject for the seating plan.");

        var existing = await seatingPlanSubjectRepository.GetListAsync(s => s.SeatingPlanId == plan.Id);
        var incoming = normalizedIds.ToHashSet();
        var toDelete = existing.Where(s => !incoming.Contains(s.ExamSubjectId)).ToList();
        var existingIds = existing.Select(s => s.ExamSubjectId).ToHashSet();
        var toInsert = normalizedIds
            .Where(id => !existingIds.Contains(id))
            .Select(id =>
            {
                var examSubject = validById[id];
                return new ExamSeatingPlanSubject(
                    guidGenerator.Create(),
                    CurrentTenant.Id,
                    plan.Id,
                    exam.Id,
                    examSubject.Id,
                    examSubject.SubjectId);
            })
            .ToList();

        if (toDelete.Count > 0)
            await seatingPlanSubjectRepository.DeleteManyAsync(toDelete, autoSave: true);
        if (toInsert.Count > 0)
            await seatingPlanSubjectRepository.InsertManyAsync(toInsert, autoSave: true);
    }

    private async Task<List<ExamSeatingPlanSubject>> GetPlanSubjectsAsync(Guid seatingPlanId) =>
        await seatingPlanSubjectRepository.GetListAsync(s => s.SeatingPlanId == seatingPlanId);

    private static List<Guid> NormalizeExamSubjectIds(
        Exam exam,
        SeatingPlanScopeType scopeType,
        IReadOnlyCollection<Guid> examSubjectIds)
    {
        var validIds = exam.ExamSubjects.Select(s => s.Id).ToHashSet();
        var normalizedIds = scopeType == SeatingPlanScopeType.AllSubjects
            ? validIds.ToList()
            : examSubjectIds.Distinct().ToList();

        if (normalizedIds.Count == 0)
            throw new UserFriendlyException("Select at least one subject for the seating plan.");

        var invalidIds = normalizedIds.Where(id => !validIds.Contains(id)).ToList();
        if (invalidIds.Count > 0)
            throw new UserFriendlyException("One or more selected subjects do not belong to this exam.");

        if (scopeType == SeatingPlanScopeType.SingleSubject && normalizedIds.Count != 1)
            throw new UserFriendlyException("A subject-wise seating plan must contain exactly one subject.");

        return normalizedIds;
    }

    private static bool HasSubjectSetChanged(
        IReadOnlyCollection<ExamSeatingPlanSubject> currentSubjects,
        IReadOnlyCollection<Guid> nextExamSubjectIds) =>
        !currentSubjects.Select(s => s.ExamSubjectId).ToHashSet().SetEquals(nextExamSubjectIds);

    private async Task EnsureSubjectWiseSubjectsAreAvailableAsync(
        Guid examId,
        Guid? currentPlanId,
        SeatingPlanScopeType scopeType,
        IReadOnlyCollection<Guid> examSubjectIds)
    {
        var requested = examSubjectIds.ToHashSet();
        var otherPlans = await seatingPlanRepository.GetListAsync(p =>
            p.ExamId == examId &&
            (!currentPlanId.HasValue || p.Id != currentPlanId.Value));
        if (otherPlans.Count == 0)
            return;

        var otherPlanIds = otherPlans.Select(p => p.Id).ToHashSet();
        var otherSubjects = await seatingPlanSubjectRepository.GetListAsync(s =>
            s.ExamId == examId && otherPlanIds.Contains(s.SeatingPlanId));
        if (otherSubjects.Any(s => requested.Contains(s.ExamSubjectId)))
            throw new UserFriendlyException("One or more selected subjects already belong to another seating plan. Open that plan or choose different subjects.");
    }

    private async Task<ExamSeatingPlan?> FindMatchingPlanAsync(
        Guid examId,
        SeatingPlanScopeType scopeType,
        IReadOnlyCollection<Guid> examSubjectIds)
    {
        var requestedIds = examSubjectIds.ToHashSet();
        var plans = await seatingPlanRepository.GetListAsync(p => p.ExamId == examId && p.ScopeType == scopeType);
        foreach (var candidate in plans)
        {
            var candidateSubjects = await GetPlanSubjectsAsync(candidate.Id);
            if (candidateSubjects.Select(s => s.ExamSubjectId).ToHashSet().SetEquals(requestedIds))
                return candidate;
        }

        return null;
    }
}
