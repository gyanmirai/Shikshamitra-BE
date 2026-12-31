using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Logging;
using ShikshaMitra.Academic.Curriculum.Settings;
using ShikshaMitra.Academic.Curriculum;
using ShikshaMitra.Academic.Notifications;
using ShikshaMitra.Academic.Timetable.Settings.WeeklyLectureSlots;
using ShikshaMitra.Academic.Timetable.Timetables;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Security.UserScope;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Guids;
using Volo.Abp.Identity;
using ShikshaMitra.Academic.Examination.Exams;
using ShikshaMitra.Academic.HomeworkAssignment;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Common;
using ShikshaMitra.TenantSettings.Divisions;
using Volo.Abp.Uow;

namespace ShikshaMitra.Academic.Curriculum;

public partial class SubjectAssignmentAppService
{
	private static void EnsureSubjectAssignmentInputIsConsistent(CreateUpdateSubjectAssignmentDto input)
	{
		if (input.Subjects == null || input.Subjects.Count == 0)
		{
			throw new BusinessException("SubjectAssignment:SubjectsRequired");
		}

		var duplicateSubjectIds = input.Subjects
			.GroupBy(s => s.SubjectId)
			.Where(g => g.Key == Guid.Empty || g.Count() > 1)
			.Select(g => g.Key)
			.ToList();
		if (duplicateSubjectIds.Count > 0)
		{
			throw new BusinessException("SubjectAssignment:DuplicateSubjectInRequest")
				.WithData("SubjectIds", JsonSerializer.Serialize(duplicateSubjectIds));
		}

		foreach (var subject in input.Subjects)
		{
			var secondaryTeacherIds = subject.SecondaryTeacherIds?
				.Where(id => id != Guid.Empty)
				.ToList() ?? [];
			var duplicateSecondaryTeacherIds = secondaryTeacherIds
				.GroupBy(id => id)
				.Where(g => g.Count() > 1)
				.Select(g => g.Key)
				.ToList();

			if (duplicateSecondaryTeacherIds.Count > 0)
			{
				throw new BusinessException("SubjectAssignment:DuplicateSecondaryTeacher")
					.WithData("SubjectId", subject.SubjectId)
					.WithData("TeacherIds", JsonSerializer.Serialize(duplicateSecondaryTeacherIds));
			}

			if (subject.PrimaryTeacherId.HasValue && secondaryTeacherIds.Contains(subject.PrimaryTeacherId.Value))
			{
				throw new BusinessException("SubjectAssignment:PrimaryTeacherCannotBeSecondary")
					.WithData("SubjectId", subject.SubjectId)
					.WithData("TeacherId", subject.PrimaryTeacherId.Value);
			}
		}
	}

	private static void NormalizeUnifiedTeacherAssignments(
		IEnumerable<SubjectAssignmentDetailDto> subjects,
		IReadOnlyCollection<AssignedSubject> existingAssignments)
	{
		var existingBySubjectId = existingAssignments.ToDictionary(assignment => assignment.SubjectId);
		foreach (var subject in subjects)
		{
			if (subject.TeacherIds == null)
			{
				continue;
			}

			var suppliedTeacherIds = subject.TeacherIds
				.Where(teacherId => teacherId != Guid.Empty)
				.ToList();
			var duplicateTeacherIds = suppliedTeacherIds
				.GroupBy(teacherId => teacherId)
				.Where(group => group.Count() > 1)
				.Select(group => group.Key)
				.ToList();
			if (duplicateTeacherIds.Count > 0)
			{
				throw new BusinessException("SubjectAssignment:DuplicateTeacher")
					.WithData("SubjectId", subject.SubjectId)
					.WithData("TeacherIds", JsonSerializer.Serialize(duplicateTeacherIds));
			}

			existingBySubjectId.TryGetValue(subject.SubjectId, out var existingAssignment);
			var existingPrimaryTeacherId = existingAssignment?.Teachers
				.FirstOrDefault(teacher => teacher.TeacherType == SubjectTeacherType.Primary)
				?.TeacherId;
			var internalPrimaryTeacherId = existingPrimaryTeacherId.HasValue &&
				suppliedTeacherIds.Contains(existingPrimaryTeacherId.Value)
					? existingPrimaryTeacherId
					: suppliedTeacherIds.Cast<Guid?>().FirstOrDefault();

			subject.PrimaryTeacherId = internalPrimaryTeacherId;
			subject.SecondaryTeacherIds = suppliedTeacherIds
				.Where(teacherId => teacherId != internalPrimaryTeacherId)
				.ToList();
		}
	}

	private Task EnsureTeachersBelongToClassAsync(Guid standardId, IEnumerable<SubjectAssignmentDetailDto> subjects) =>
		teacherEligibilityManager.EnsureEligibleAsync(standardId, subjects.ToDictionary(
			subject => subject.SubjectId,
			subject => (subject.PrimaryTeacherId.HasValue ? new[] { subject.PrimaryTeacherId.Value } : Array.Empty<Guid>())
				.Concat(subject.SecondaryTeacherIds ?? []).Where(id => id != Guid.Empty).Distinct().ToList()));

	private async Task EnsureNewTeacherAssignmentsAreActiveAsync(
		IEnumerable<SubjectAssignmentDetailDto> subjects,
		IReadOnlyCollection<AssignedSubject> existingAssignments)
	{
		var existingBySubjectId = existingAssignments.ToDictionary(assignment => assignment.SubjectId);
		var newTeacherIds = new HashSet<Guid>();
		foreach (var subject in subjects)
		{
			existingBySubjectId.TryGetValue(subject.SubjectId, out var existingAssignment);
			var existingPrimaryTeacherId = existingAssignment?.Teachers
				.FirstOrDefault(teacher => teacher.TeacherType == SubjectTeacherType.Primary)?.TeacherId;
			if (subject.PrimaryTeacherId.HasValue &&
				subject.PrimaryTeacherId.Value != Guid.Empty &&
				subject.PrimaryTeacherId.Value != existingPrimaryTeacherId)
			{
				newTeacherIds.Add(subject.PrimaryTeacherId.Value);
			}

			var existingSecondaryTeacherIds = existingAssignment?.Teachers
				.Where(teacher => teacher.TeacherType == SubjectTeacherType.Secondary)
				.Select(teacher => teacher.TeacherId)
				.ToHashSet() ?? [];
			foreach (var secondaryTeacherId in subject.SecondaryTeacherIds ?? [])
			{
				if (secondaryTeacherId != Guid.Empty && !existingSecondaryTeacherIds.Contains(secondaryTeacherId))
				{
					newTeacherIds.Add(secondaryTeacherId);
				}
			}
		}

		if (newTeacherIds.Count == 0)
		{
			return;
		}

		var today = DateOnly.FromDateTime(Clock.Now);
		var activeTeacherIds = (await employeeRepository.GetListAsync(employee =>
			Enumerable.Contains(newTeacherIds, employee.Id) &&
			employee.EmployeeGroup == EmployeeGroupType.Teaching &&
			employee.EmployeeStatusType == EmployeeStatusType.Active &&
			(employee.DateOfJoining == null || employee.DateOfJoining <= today)))
			.Select(employee => employee.Id)
			.ToHashSet();
		var invalidTeacherIds = newTeacherIds
			.Where(teacherId => !activeTeacherIds.Contains(teacherId))
			.ToList();

		if (invalidTeacherIds.Count > 0)
		{
			throw new BusinessException(CurriculumErrorCodes.SubjectAssignmentTeacherMustBeActive)
				.WithData("TeacherIds", JsonSerializer.Serialize(invalidTeacherIds));
		}
	}

	private async Task EnsureSubjectsAreNotAlreadyAssignedAsync(
		Guid classId,
		IEnumerable<Guid> subjectIds,
		IEnumerable<Guid> excludedAssignmentIds)
	{
		var requestedSubjectIds = subjectIds.Distinct().ToList();
		var excludedIds = excludedAssignmentIds.Distinct().ToList();
		if (requestedSubjectIds.Count == 0)
		{
			return;
		}

		var duplicateCount = await assignmentRepository.CountAsync(a =>
			a.StandardId == classId &&
			a.Status != SubjectStatus.Archived &&
			requestedSubjectIds.Contains(a.SubjectId) &&
			!excludedIds.Contains(a.Id));

		if (duplicateCount > 0)
		{
			throw new BusinessException("SubjectAssignment:SubjectAlreadyAssignedInClass")
				.WithData("ClassId", classId)
				.WithData("SubjectIds", JsonSerializer.Serialize(requestedSubjectIds));
		}
	}

	private async Task<AssignmentListUsage> LoadAssignmentListUsageAsync(
		Guid standardId,
		List<Guid> subjectIds,
		List<Guid> electiveGroupIds,
		Dictionary<Guid, int> timetableSubjectCounts)
	{
		var subjectOrGroupIds = subjectIds.Concat(electiveGroupIds).Distinct().ToList();
		var examQuery = await examRepository.GetQueryableAsync();
		var examSubjects = await AsyncExecuter.ToListAsync(examQuery.Where(exam => exam.StandardId == standardId)
			.SelectMany(exam => exam.ExamSubjects, (exam, subject) => new { ExamId = exam.Id, subject.SubjectId })
			.Where(subject => subjectOrGroupIds.Contains(subject.SubjectId)).Distinct());
		var homeworkQuery = await homeworkRepository.GetQueryableAsync();
		var homeworkCounts = await AsyncExecuter.ToListAsync(homeworkQuery
			.Where(homework => homework.StandardId == standardId && subjectIds.Contains(homework.SubjectId))
			.GroupBy(homework => homework.SubjectId).Select(group => new { SubjectId = group.Key, Count = group.Count() }));
		var assignmentQuery = await learningTaskAssignmentRepository.GetQueryableAsync();
		var assignmentCounts = await AsyncExecuter.ToListAsync(assignmentQuery
			.Where(assignment => assignment.StandardId == standardId && subjectIds.Contains(assignment.SubjectId))
			.GroupBy(assignment => assignment.SubjectId).Select(group => new { SubjectId = group.Key, Count = group.Count() }));
		var timetableQuery = await timetableRepository.GetQueryableAsync();
		var timetableGroups = await AsyncExecuter.ToListAsync(timetableQuery
			.Where(timetable => timetable.StandardId == standardId)
			.SelectMany(timetable => timetable.Slots)
			.Where(slot => slot.ElectiveGroupId.HasValue && electiveGroupIds.Contains(slot.ElectiveGroupId.Value))
			.GroupBy(slot => slot.ElectiveGroupId!.Value)
			.Select(group => new { GroupId = group.Key, Count = group.Count() }));
		return new AssignmentListUsage(
			timetableSubjectCounts,
			timetableGroups.ToDictionary(group => group.GroupId, group => group.Count),
			examSubjects.ToLookup(subject => subject.SubjectId, subject => subject.ExamId),
			homeworkCounts.ToDictionary(group => group.SubjectId, group => group.Count),
			assignmentCounts.ToDictionary(group => group.SubjectId, group => group.Count));
	}

	private static List<string> BuildAssignmentUsageParts(
		AssignmentListUsage usage, IEnumerable<Guid> subjectIds, Guid? electiveGroupId, int chapterCount)
	{
		var ids = subjectIds.Distinct().ToList();
		var parts = new List<string>();
		if (chapterCount > 0) parts.Add($"{chapterCount} syllabus chapter(s)");
		var slots = ids.Sum(id => usage.TimetableSubjects.GetValueOrDefault(id)) +
			(electiveGroupId.HasValue ? usage.TimetableGroups.GetValueOrDefault(electiveGroupId.Value) : 0);
		if (slots > 0) parts.Add($"{slots} timetable slot(s)");
		var examSubjectIds = electiveGroupId.HasValue ? ids.Append(electiveGroupId.Value) : ids;
		var exams = examSubjectIds.SelectMany(id => usage.ExamsBySubject[id]).Distinct().Count();
		if (exams > 0) parts.Add($"{exams} exam(s)");
		var homeworks = ids.Sum(id => usage.Homeworks.GetValueOrDefault(id));
		if (homeworks > 0) parts.Add($"{homeworks} homework(s)");
		var assignments = ids.Sum(id => usage.Assignments.GetValueOrDefault(id));
		if (assignments > 0) parts.Add($"{assignments} assignment(s)");
		return parts;
	}

	private sealed record AssignmentListUsage(
		Dictionary<Guid, int> TimetableSubjects,
		Dictionary<Guid, int> TimetableGroups,
		ILookup<Guid, Guid> ExamsBySubject,
		Dictionary<Guid, int> Homeworks,
		Dictionary<Guid, int> Assignments);

	private async Task<List<string>> GetAssignmentUsagePartsAsync(
		Guid standardId,
		IReadOnlyCollection<Guid> subjectIds,
		Guid? electiveGroupId,
		int chapterCount = 0)
	{
		var usageParts = new List<string>();

		if (chapterCount > 0)
		{
			usageParts.Add($"{chapterCount} syllabus chapter(s)");
		}

		var timetables = await timetableRepository.GetByStandardIdAsync(standardId);
		var timetableSlotSubjectsCount = timetables
			.SelectMany(t => t.Slots)
			.SelectMany(s => s.Subjects)
			.Count(ss => subjectIds.Contains(ss.SubjectId));
		var timetableSlotElectivesCount = electiveGroupId.HasValue
			? timetables.SelectMany(t => t.Slots).Count(s => s.ElectiveGroupId == electiveGroupId.Value)
			: 0;
		var totalTimetableSlots = timetableSlotSubjectsCount + timetableSlotElectivesCount;
		if (totalTimetableSlots > 0)
		{
			usageParts.Add($"{totalTimetableSlots} timetable slot(s)");
		}

		var examCount = await examRepository.CountAsync(e =>
			e.StandardId == standardId &&
			e.ExamSubjects.Any(es => subjectIds.Contains(es.SubjectId) ||
				(electiveGroupId.HasValue && es.SubjectId == electiveGroupId.Value)));
		if (examCount > 0)
		{
			usageParts.Add($"{examCount} exam(s)");
		}

		var homeworkCount = await homeworkRepository.CountAsync(h =>
			h.StandardId == standardId &&
			subjectIds.Contains(h.SubjectId));
		if (homeworkCount > 0)
		{
			usageParts.Add($"{homeworkCount} homework(s)");
		}

		var learningTaskCount = await learningTaskAssignmentRepository.CountAsync(a =>
			a.StandardId == standardId &&
			subjectIds.Contains(a.SubjectId));
		if (learningTaskCount > 0)
		{
			usageParts.Add($"{learningTaskCount} assignment(s)");
		}

		return usageParts;
	}

	private async Task EnsureTeacherRemovalAllowedAsync(
		AssignedSubject existingSubject,
		SubjectAssignmentDetailDto inputSubject)
	{
		var existingTeacherIds = existingSubject.Teachers
			.Select(t => t.TeacherId)
			.Distinct()
			.ToHashSet();
		var requestedTeacherIds = new HashSet<Guid>();
		if (inputSubject.PrimaryTeacherId.HasValue && inputSubject.PrimaryTeacherId.Value != Guid.Empty)
		{
			requestedTeacherIds.Add(inputSubject.PrimaryTeacherId.Value);
		}
		foreach (var secondaryTeacherId in inputSubject.SecondaryTeacherIds ?? [])
		{
			if (secondaryTeacherId != Guid.Empty)
			{
				requestedTeacherIds.Add(secondaryTeacherId);
			}
		}

		var removedTeacherIds = existingTeacherIds.Except(requestedTeacherIds).ToList();
		// Replacing a primary teacher transfers current unrecorded plans and timetable slots.
		// Historical/recorded lessons keep their author and must not prevent a staff change.
		if (inputSubject.PrimaryTeacherId.HasValue && inputSubject.PrimaryTeacherId != Guid.Empty)
		{
			var previousPrimary = existingSubject.Teachers
				.FirstOrDefault(teacher => teacher.TeacherType == SubjectTeacherType.Primary)?.TeacherId;
			removedTeacherIds.RemoveAll(teacherId => teacherId == previousPrimary);
		}
		if (removedTeacherIds.Count == 0)
		{
			return;
		}

		var activeLessonPlans = await lessonPlanRepository.GetListAsync(lp =>
			lp.StandardId == existingSubject.StandardId &&
			lp.SubjectId == existingSubject.SubjectId &&
			removedTeacherIds.Contains(lp.TeacherId) &&
			lp.Status != LessonPlanStatus.Rejected);

		if (activeLessonPlans.Count > 0)
		{
			throw new BusinessException("SubjectAssignment:CannotRemoveTeacherWithActiveLessonPlans")
				.WithData("AssignmentId", existingSubject.Id)
				.WithData("SubjectId", existingSubject.SubjectId)
				.WithData("TeacherIds", JsonSerializer.Serialize(removedTeacherIds))
				.WithData("LessonPlanCount", activeLessonPlans.Count);
		}

		var lessonPlanIds = activeLessonPlans.Select(lp => lp.Id).ToList();
		if (lessonPlanIds.Count > 0)
		{
			var submittedDiaryCount = await teacherDiaryRepository.CountAsync(td =>
				lessonPlanIds.Contains(td.LessonPlanId) &&
				removedTeacherIds.Contains(td.TeacherId) &&
				td.Status == TeacherDiaryStatus.Submitted);
			if (submittedDiaryCount > 0)
			{
				throw new BusinessException("SubjectAssignment:CannotRemoveTeacherWithSubmittedDiary")
					.WithData("AssignmentId", existingSubject.Id)
					.WithData("SubjectId", existingSubject.SubjectId)
					.WithData("TeacherIds", JsonSerializer.Serialize(removedTeacherIds))
					.WithData("DiaryCount", submittedDiaryCount);
			}
		}
	}

	private async Task EnsureAssignmentRemovalAllowedAsync(AssignedSubject assignment)
	{
		var blockers = new List<string>();
		var activeLessonPlanCount = await lessonPlanRepository.CountAsync(lp =>
			lp.StandardId == assignment.StandardId &&
			lp.SubjectId == assignment.SubjectId &&
			lp.Status != LessonPlanStatus.Rejected);
		if (activeLessonPlanCount > 0)
		{
			blockers.Add($"{activeLessonPlanCount} active lesson plan(s)");
		}

		var publishedHomeworkCount = await homeworkRepository.CountAsync(h =>
			h.StandardId == assignment.StandardId &&
			h.SubjectId == assignment.SubjectId &&
			(h.Status == HomeworkStatus.Published || h.IsPublished || h.DivisionSchedules.Any(d => d.IsPublished)));
		if (publishedHomeworkCount > 0)
		{
			blockers.Add($"{publishedHomeworkCount} published homework(s)");
		}

		var publishedAssignmentCount = await learningTaskAssignmentRepository.CountAsync(a =>
			a.StandardId == assignment.StandardId &&
			a.SubjectId == assignment.SubjectId &&
			(a.Status == AssignmentStatus.Published || a.DivisionSchedules.Any(d => d.IsPublished)));
		if (publishedAssignmentCount > 0)
		{
			blockers.Add($"{publishedAssignmentCount} published assignment(s)");
		}

		if (blockers.Count > 0)
		{
			throw new BusinessException("SubjectAssignment:CannotArchiveOrDeleteActiveAssignment")
				.WithData("AssignmentId", assignment.Id)
				.WithData("SubjectId", assignment.SubjectId)
				.WithData("Blockers", blockers);
		}
	}

	private static void EnsureSubjectAssignmentStatusTransitionAllowed(AssignedSubject assignment, SubjectStatus targetStatus)
	{
		if (assignment.Status == SubjectStatus.Archived && targetStatus != SubjectStatus.Archived)
		{
			throw new BusinessException("SubjectAssignment:ArchivedAssignmentCannotBeReopened")
				.WithData("AssignmentId", assignment.Id)
				.WithData("SubjectName", (assignment.Subject?.Name)!);
		}

		if (assignment.Status == SubjectStatus.Inactive && targetStatus == SubjectStatus.Published)
		{
			throw new BusinessException("SubjectAssignment:InactiveAssignmentCannotBePublished")
				.WithData("AssignmentId", assignment.Id)
				.WithData("SubjectName", (assignment.Subject?.Name)!);
		}
	}

	private static void EnsureSubjectAssignmentReadyToPublish(AssignedSubject assignment)
	{
		var blockers = new List<string>();
		if (string.IsNullOrWhiteSpace(assignment.SubjectCode)) blockers.Add("Subject code is missing.");

		if (blockers.Count > 0)
		{
			throw new BusinessException("SubjectAssignment:PublishReadinessFailed")
				.WithData("AssignmentId", assignment.Id)
				.WithData("SubjectName", (assignment.Subject?.Name)!)
				.WithData("Blockers", blockers);
		}
	}
}
