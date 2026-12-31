using System.Threading.Tasks;
using ShikshaMitra.Academic.Examination.Exams.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Domain.Entities;
using System;
using Volo.Abp;
using System.Linq;

using System.Collections.Generic;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Academic.Calendar;
using ShikshaMitra.Academic.Curriculum;
using ShikshaMitra.Academic.Curriculum.Settings;
using ShikshaMitra.Academic.Examination.Settings;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Academic.Examination.Results;
using ShikshaMitra.Academic.Notifications;
using ShikshaMitra.Students;
using ShikshaMitra.Students.StudentEnrollments;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.Standards;
using ShikshaMitra.TenantSettings.RoomsManagement.Rooms;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Identity;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Uow;
using ShikshaMitra.Academic.Examination.SeatAllocation;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.HR.Employees;

namespace ShikshaMitra.Academic.Examination.Exams;

public partial class ExamAppService
{
	private async Task EnsureMarksEditableAsync(Guid examId, Guid subjectId, Guid divisionId)
	{
		var state = (await examMarksWorkflowStateRepository.GetListAsync(w =>
			w.ExamId == examId &&
			w.SubjectId == subjectId &&
			w.DivisionId == divisionId))
			.FirstOrDefault();

		if (state != null)
		{
			EnsureMarksEditableState(state);
		}
	}

	private async Task EnsureElectiveAssignmentsReadyAsync(Guid standardId, IReadOnlyCollection<Guid> divisionIds, IReadOnlyCollection<Guid> subjectIds)
	{
		if (divisionIds.Count == 0 || subjectIds.Count == 0)
		{
			return;
		}

		var electiveAssignments = await assignmentRepository.GetListAsync(a =>
			a.StandardId == standardId &&
			subjectIds.Contains(a.SubjectId) &&
			a.ElectiveGroupId.HasValue);

		var electiveGroupIds = electiveAssignments
			.Select(a => a.ElectiveGroupId!.Value)
			.Distinct()
			.ToList();

		if (electiveGroupIds.Count == 0)
		{
			return;
		}

		var academicMediumId = await GetAcademicMediumIdForStandardAsync(standardId);
		var validDivisionIds = divisionIds.Where(id => id != Guid.Empty).Distinct().ToList();
		var students = await studentRepository.GetListAsync(s =>
			s.AcademicMediumId == academicMediumId &&
			s.StandardId == standardId &&
			s.DivisionId.HasValue &&
			validDivisionIds.Contains(s.DivisionId.Value) &&
			s.Status == StudentLifeCycleStatusEnum.Enrolled &&
			s.AdmissionApprovalStatus == StudentEnrollmentApprovalState.Approved &&
			!s.IsDeleted);

		if (students.Count == 0)
		{
			return;
		}

		var studentIds = students.Select(s => s.Id).ToList();
		var selections = await studentElectiveSelectionRepository.GetListAsync(s =>
			studentIds.Contains(s.StudentId) &&
			electiveGroupIds.Contains(s.ElectiveGroupId));

		foreach (var groupId in electiveGroupIds)
		{
			foreach (var divisionId in validDivisionIds)
			{
				var divisionStudentIds = students
					.Where(s => s.DivisionId == divisionId)
					.Select(s => s.Id)
					.ToList();

				if (divisionStudentIds.Count == 0)
				{
					continue;
				}

				var divisionSelections = selections
					.Where(s => s.ElectiveGroupId == groupId && divisionStudentIds.Contains(s.StudentId))
					.ToList();

				var isReady = divisionSelections.Count == divisionStudentIds.Count && divisionSelections.All(s => s.IsLocked);
				if (!isReady)
				{
					throw new UserFriendlyException("Elective subject assignment is pending for this class and division. Please assign every student and lock the elective subject selection before scheduling this elective subject.");
				}
			}
		}
	}

	private async Task AttachMissingElectiveScheduleSubjectsAsync(Exam exam, ExamScheduleRequestDto input)
	{
		var existingSubjectIds = exam.ExamSubjects.Select(s => s.SubjectId).ToHashSet();
		var missingElectiveRows = input.Subjects
			.Where(s => s.SubjectId != Guid.Empty &&
				s.ElectiveGroupId.HasValue &&
				!existingSubjectIds.Contains(s.SubjectId))
			.GroupBy(s => new { s.SubjectId, ElectiveGroupId = s.ElectiveGroupId!.Value })
			.Select(g => g.Key)
			.ToList();

		if (missingElectiveRows.Count == 0)
		{
			return;
		}

		var missingSubjectIds = missingElectiveRows.Select(x => x.SubjectId).Distinct().ToList();
		var electiveGroupIds = missingElectiveRows.Select(x => x.ElectiveGroupId).Distinct().ToList();
		var assignments = await assignmentRepository.GetListAsync(a =>
			a.StandardId == exam.StandardId &&
			missingSubjectIds.Contains(a.SubjectId) &&
			a.ElectiveGroupId.HasValue &&
			electiveGroupIds.Contains(a.ElectiveGroupId.Value));
		var assignmentKeys = assignments
			.Select(a => (a.SubjectId, ElectiveGroupId: a.ElectiveGroupId!.Value))
			.ToHashSet();
		var selectedSubjectIdsByGroup = await GetSelectedElectiveSubjectIdsByGroupAsync(
			exam.StandardId,
			exam.ExamDivisions.Select(x => x.DivisionId).ToList(),
			electiveGroupIds);

		foreach (var row in missingElectiveRows)
		{
			if (!assignmentKeys.Contains((row.SubjectId, row.ElectiveGroupId)))
			{
				continue;
			}

			if (!selectedSubjectIdsByGroup.TryGetValue(row.ElectiveGroupId, out var selectedSubjectIds) ||
				!selectedSubjectIds.Contains(row.SubjectId))
			{
				continue;
			}

			exam.AddSubject(new ExamSubject(GuidGenerator.Create(), exam.Id, row.SubjectId));
			existingSubjectIds.Add(row.SubjectId);
		}
	}

	private async Task<Dictionary<Guid, HashSet<Guid>>> GetSelectedElectiveSubjectIdsByGroupAsync(
		Guid standardId,
		IReadOnlyCollection<Guid> divisionIds,
		IReadOnlyCollection<Guid> electiveGroupIds)
	{
		var validDivisionIds = divisionIds.Where(id => id != Guid.Empty).Distinct().ToList();
		var validElectiveGroupIds = electiveGroupIds.Where(id => id != Guid.Empty).Distinct().ToList();
		if (validDivisionIds.Count == 0 || validElectiveGroupIds.Count == 0)
		{
			return new Dictionary<Guid, HashSet<Guid>>();
		}

		var academicMediumId = await GetAcademicMediumIdForStandardAsync(standardId);
		var students = await studentRepository.GetListAsync(s =>
			s.AcademicMediumId == academicMediumId &&
			s.StandardId == standardId &&
			s.DivisionId.HasValue &&
			validDivisionIds.Contains(s.DivisionId.Value) &&
			s.Status == StudentLifeCycleStatusEnum.Enrolled &&
			s.AdmissionApprovalStatus == StudentEnrollmentApprovalState.Approved &&
			!s.IsDeleted);

		var studentIds = students.Select(s => s.Id).ToList();
		if (studentIds.Count == 0)
		{
			return new Dictionary<Guid, HashSet<Guid>>();
		}

		var selections = await studentElectiveSelectionRepository.GetListAsync(s =>
			studentIds.Contains(s.StudentId) &&
			validElectiveGroupIds.Contains(s.ElectiveGroupId) &&
			s.IsLocked);

		return selections
			.GroupBy(s => s.ElectiveGroupId)
			.ToDictionary(
				g => g.Key,
				g => g.Select(s => s.SelectedSubjectId).ToHashSet());
	}

	private async Task<Guid> GetAcademicMediumIdForStandardAsync(Guid standardId)
	{
		var (_, mediumId) = await GetStandardScopeIdsAsync(standardId);
		return mediumId;
	}

	private async Task<(Guid StageId, Guid MediumId)> GetStandardScopeIdsAsync(Guid standardId)
	{
		var stageId = await AsyncExecuter.FirstOrDefaultAsync((await standardRepository.GetQueryableAsync())
			.Where(standard => standard.Id == standardId).Select(standard => (Guid?)standard.EducationMediumStageId))
			?? throw new EntityNotFoundException(typeof(Standard), standardId);
		var mediumId = await AsyncExecuter.FirstOrDefaultAsync((await educationMediumStageRepository.GetQueryableAsync())
			.Where(stage => stage.Id == stageId).Select(stage => (Guid?)stage.EducationMediumId))
			?? throw new EntityNotFoundException(typeof(EducationMediumStage), stageId);
		return (stageId, mediumId);
	}

	private async Task<Guid?> GetElectiveGroupIdForSubjectAsync(Guid standardId, Guid subjectId)
	{
		var assignment = (await assignmentRepository.GetListAsync(a =>
			a.StandardId == standardId &&
			a.SubjectId == subjectId &&
			a.ElectiveGroupId.HasValue))
			.FirstOrDefault();

		return assignment?.ElectiveGroupId;
	}

	private async Task<(IQueryable<Student> Query, Guid? ElectiveGroupId)> GetEligibleStudentsQueryAsync(
		Exam exam, Guid subjectId, Guid divisionId)
	{
		var students = await GetEnrolledExamStudentsQueryAsync(exam.StandardId, [divisionId]);

		var electiveGroupId = await GetElectiveGroupIdForSubjectAsync(exam.StandardId, subjectId);
		if (!electiveGroupId.HasValue)
		{
			return (students, null);
		}

		var selections = (await studentElectiveSelectionRepository.GetQueryableAsync()).Where(s =>
			s.ElectiveGroupId == electiveGroupId.Value &&
			s.SelectedSubjectId == subjectId && s.IsLocked);

		return (students.Where(student => selections.Any(selection => selection.StudentId == student.Id)), electiveGroupId);
	}

	private async Task<IQueryable<Student>> GetEnrolledExamStudentsQueryAsync(Guid standardId, IReadOnlyCollection<Guid> divisionIds)
	{
		var tenantId = CurrentTenant.Id;
		var placement = await AsyncExecuter.FirstOrDefaultAsync((await standardRepository.GetQueryableAsync())
			.Where(standard => standard.Id == standardId && standard.TenantId == tenantId)
			.Select(standard => new
			{
				StageId = standard.EducationMediumStageId,
				MediumId = standard.EducationMediumStage.EducationMediumId,
				BoardId = standard.EducationMediumStage.EducationMedium.EducationBoardId,
				YearId = standard.EducationMediumStage.EducationMedium.EducationBoard.AcademicYearId
			})) ?? throw new EntityNotFoundException(typeof(Standard), standardId);

		var enrollments = (await studentEnrollmentRepository.GetQueryableAsync())
			.Where(enrollment => enrollment.TenantId == tenantId && enrollment.AcademicYearId == placement.YearId);
		return (await studentRepository.GetQueryableAsync()).Where(student =>
			student.TenantId == tenantId &&
			student.Status == StudentLifeCycleStatusEnum.Enrolled &&
			student.AcademicYearId == placement.YearId &&
			student.AcademicBoardId == placement.BoardId &&
			student.AcademicMediumId == placement.MediumId &&
			student.AcademicMediumStageId == placement.StageId &&
			student.StandardId == standardId &&
			student.DivisionId.HasValue && Enumerable.Contains(divisionIds, student.DivisionId.Value) &&
			(enrollments.Any(enrollment => enrollment.StudentId == student.Id && enrollment.IsActive &&
				enrollment.StandardId == standardId && enrollment.DivisionId == student.DivisionId) ||
			 student.AdmissionApprovalStatus == StudentEnrollmentApprovalState.Approved &&
			 !enrollments.Any(enrollment => enrollment.StudentId == student.Id)));
	}

	private async Task<List<Guid>> GetRequiredSubjectIdsForDivisionAsync(Exam exam, Guid divisionId)
	{
		var subjectIds = exam.ExamSubjects.Select(subject => subject.SubjectId).Distinct().ToList();
		var assignments = await AsyncExecuter.ToListAsync((await assignmentRepository.GetQueryableAsync())
			.Where(assignment => assignment.StandardId == exam.StandardId && subjectIds.Contains(assignment.SubjectId) && assignment.ElectiveGroupId.HasValue)
			.Select(assignment => new { assignment.SubjectId, GroupId = assignment.ElectiveGroupId!.Value }));
		var groups = assignments.GroupBy(assignment => assignment.SubjectId)
			.ToDictionary(group => group.Key, group => group.First().GroupId);
		if (groups.Count == 0) return subjectIds;
		var students = await GetEnrolledExamStudentsQueryAsync(exam.StandardId, [divisionId]);
		var groupIds = groups.Values.Distinct().ToList();
		var selections = await AsyncExecuter.ToListAsync((await studentElectiveSelectionRepository.GetQueryableAsync())
			.Where(selection => selection.IsLocked && groupIds.Contains(selection.ElectiveGroupId) && students.Any(student => student.Id == selection.StudentId))
			.Select(selection => new { selection.ElectiveGroupId, selection.SelectedSubjectId }).Distinct());
		var selected = selections.Select(selection => (selection.ElectiveGroupId, selection.SelectedSubjectId)).ToHashSet();
		return subjectIds.Where(id => !groups.TryGetValue(id, out var groupId) || selected.Contains((groupId, id))).ToList();
	}

	private async Task EnsureElectiveSubjectUsableForDivisionAsync(Exam exam, Guid subjectId, Guid divisionId)
	{
		var electiveGroupId = await GetElectiveGroupIdForSubjectAsync(exam.StandardId, subjectId);
		if (!electiveGroupId.HasValue)
		{
			return;
		}

		var (students, _) = await GetEligibleStudentsQueryAsync(exam, subjectId, divisionId);
		if (!await AsyncExecuter.AnyAsync(students))
		{
			throw new UserFriendlyException("No student in this class and division is assigned to the selected elective subject. Configure marks for the elective subject selected by students.");
		}
	}

	private async Task EnsureStudentCanTakeSubjectAsync(Exam exam, Guid subjectId, Student student)
	{
		var electiveGroupId = await GetElectiveGroupIdForSubjectAsync(exam.StandardId, subjectId);
		if (!electiveGroupId.HasValue)
		{
			return;
		}

		var selection = (await studentElectiveSelectionRepository.GetListAsync(s =>
			s.StudentId == student.Id &&
			s.ElectiveGroupId == electiveGroupId.Value))
			.FirstOrDefault();

		if (selection == null || !selection.IsLocked)
		{
			throw new UserFriendlyException("Elective subject assignment is pending for this student. Please lock elective subject selection before entering marks.");
		}

		if (selection.SelectedSubjectId != subjectId)
		{
			throw new UserFriendlyException("This student is not assigned to the selected elective subject.");
		}
	}

	private async Task EnsureOfficialResultAllowsMarkChangesAsync(Guid examId, Guid divisionId)
	{
		var results = await resultHeaderRepository.GetQueryableAsync();
		if (await AsyncExecuter.AnyAsync(results.Where(result => result.ExamId == examId && result.DivisionId == divisionId &&
			(result.Status == ExamResultStatus.Published || result.Status == ExamResultStatus.Frozen))))
		{
			throw new UserFriendlyException("An official result exists for this division. A result correction must be authorized before changing its marks.")
			{
				Code = "Academic:Exam:OfficialResultLocked"
			};
		}
	}

	private static void EnsureMarkMatchesDivision(ExamMark? mark, Guid divisionId)
	{
		if (mark != null && mark.DivisionId != divisionId)
			throw new UserFriendlyException("This student's marks belong to a different exam division. Ask an examination administrator to reconcile the student's exam record.");
	}

	private static void EnsureMarksEditableState(ExamMarksWorkflowState state)
	{
		if (state.Status is not (ExamMarksWorkflowStatus.Draft or ExamMarksWorkflowStatus.ChangesRequested))
		{
			throw new UserFriendlyException("Marks can be edited only in Draft or Changes Requested status.");
		}
	}

	private static void EnsureDivisionBelongsToExam(Exam exam, Guid divisionId)
	{
		if (exam.ExamDivisions.All(x => x.DivisionId != divisionId))
		{
			throw new UserFriendlyException("Selected division does not belong to this exam.");
		}
	}

	private async Task EnsureMarksDivisionAccessAsync(Exam exam, Guid divisionId)
	{
		EnsureDivisionBelongsToExam(exam, divisionId);
		await EnsureCanAccessClassDivisionsAsync(exam.StandardId, [divisionId],
			exam.ExamSubjects.Select(subject => subject.SubjectId).ToList());
	}

	private async Task ValidateScheduleConflictsAsync(Guid examId, Exam currentExam, List<NormalizedExamSubjectSchedule> subjects)
	{
		// Only validate entries that have a fully-specified time window
		var incomingScheduled = subjects
			.Where(s => s.StartTime.HasValue && s.EndTime.HasValue)
			.ToList();

		if (incomingScheduled.Count == 0)
			return;

		var currentDivisionIds = currentExam.ExamDivisions
			.Select(d => d.DivisionId)
			.ToHashSet();

		if (currentDivisionIds.Count == 0)
			return;

		// Load all other exams for the same standard (with divisions + subjects)
		var otherExamsQuery = (await examRepository.WithDetailsAsync())
			.Where(e => e.Id != examId && e.StandardId == currentExam.StandardId);

		var otherExams = await AsyncExecuter.ToListAsync(otherExamsQuery);

		// Keep only exams that share at least one division with the current exam
		var conflictCandidateSubjects = otherExams
			.Where(e => e.ExamDivisions.Any(d => currentDivisionIds.Contains(d.DivisionId)))
			.SelectMany(e => e.ExamSubjects)
			.Where(es => es.ExamDate.HasValue && es.StartTime.HasValue && es.EndTime.HasValue)
			.ToList();

		if (conflictCandidateSubjects.Count == 0)
			return;

		foreach (var incoming in incomingScheduled)
		{
			var incomingStart = incoming.StartTime!.Value;
			var incomingEnd = incoming.EndTime!.Value;

			// Find all existing subjects on the same day whose window overlaps
			var dayOverlaps = conflictCandidateSubjects
				.Where(es =>
				{
					var existingStart = es.ExamDate!.Value.Date.Add(es.StartTime!.Value.TimeOfDay);
					var existingEnd = es.ExamDate.Value.Date.Add(es.EndTime!.Value.TimeOfDay);
					return existingStart.Date == incomingStart.Date &&
						existingStart < incomingEnd &&
						existingEnd > incomingStart;
				})
				.ToList();

			if (dayOverlaps.Count == 0)
				continue;

			// More specific check first: same subject already scheduled in the overlapping slot
			var subjectId = incoming.ElectiveGroupId ?? incoming.SubjectId;
			var duplicateSubject = dayOverlaps
				.FirstOrDefault(es => es.SubjectId == subjectId);

			if (duplicateSubject != null)
			{
				throw new BusinessException(ExamErrorCodes.DuplicateSubjectSchedule)
					.WithData("SubjectId", subjectId)
					.WithData("ExamDate", incomingStart.Date.ToString("yyyy-MM-dd"))
					.WithData("message", $"This subject already has an exam scheduled on {incomingStart.Date:dd MMM yyyy}. Please choose a different date.");
			}

			// General overlap: a different subject in the same class+division occupies this time slot
			var conflictingSubject = dayOverlaps.First();
			throw new BusinessException(ExamErrorCodes.ScheduleOverlap)
				.WithData("ExamDate", incomingStart.Date.ToString("yyyy-MM-dd"))
				.WithData("StartTime", conflictingSubject.StartTime!.Value.ToString("HH:mm"))
				.WithData("EndTime", conflictingSubject.EndTime!.Value.ToString("HH:mm"))
				.WithData("message", $"Another exam is already scheduled on {incomingStart.Date:dd MMM yyyy} between {conflictingSubject.StartTime!.Value:HH:mm} and {conflictingSubject.EndTime!.Value:HH:mm}. Please choose a different time.");
		}
	}
	// ─── Workflow helpers ──────────────────────────────────────────────────────
}
