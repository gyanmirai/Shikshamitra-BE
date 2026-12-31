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
	[Authorize(EditPermission)]
	[UnitOfWork(true)]
	public async Task<CopySubjectAssignmentsResultDto> CopyAsync(CopySubjectAssignmentsDto input)
	{
		if (input.SourceClassId == Guid.Empty || input.TargetClassId == Guid.Empty)
		{
			throw new BusinessException("SubjectAssignment:CopyClassRequired");
		}

		if (input.SourceClassId == input.TargetClassId)
		{
			throw new BusinessException("SubjectAssignment:CopySourceAndTargetSame");
		}

		await assignmentScope.EnsureClassAsync(input.SourceClassId);
		await assignmentScope.EnsureClassAsync(input.TargetClassId);

		var conflictStrategy = (input.ConflictStrategy ?? "SKIP").Trim().ToUpperInvariant();
		if (conflictStrategy is not ("SKIP" or "OVERWRITE"))
		{
			throw new BusinessException("SubjectAssignment:InvalidCopyConflictStrategy")
				.WithData("ConflictStrategy", input.ConflictStrategy ?? string.Empty);
		}

		var requestedSubjectIds = input.SubjectIds?
			.Where(id => id != Guid.Empty)
			.Distinct()
			.ToHashSet();

		var query = await assignmentRepository.WithDetailsAsync(
			a => a.Teachers,
			a => a.Documents);

		var sourceQuery = query.Where(a =>
			a.StandardId == input.SourceClassId &&
			a.Status != SubjectStatus.Archived &&
			a.Status != SubjectStatus.Inactive);
		if (requestedSubjectIds is { Count: > 0 })
		{
			sourceQuery = sourceQuery.Where(a => requestedSubjectIds.Contains(a.SubjectId));
		}

		var sourceAssignments = await AsyncExecuter.ToListAsync(sourceQuery);

		if (sourceAssignments.Count == 0)
		{
			throw new BusinessException("SubjectAssignment:CopySourceEmpty")
				.WithData("SourceClassId", input.SourceClassId);
		}

		// An elective group is stored as one AssignedSubject row per constituent
		// subject. Older/corrupted copied groups can contain only the first row,
		// while the group definition still contains every constituent subject.
		// Expand that definition here so copying the group repairs the missing
		// assignment rows instead of reproducing the incomplete group.
		var sourceElectiveGroupIds = sourceAssignments
			.Where(a => a.ElectiveGroupId.HasValue)
			.Select(a => a.ElectiveGroupId!.Value)
			.Distinct()
			.ToList();
		var sourceElectiveGroups = sourceElectiveGroupIds.Count == 0
			? new List<ElectiveGroup>()
			: await AsyncExecuter.ToListAsync(
				(await electiveGroupRepository.WithDetailsAsync(g => g.Subjects))
					.Where(g => sourceElectiveGroupIds.Contains(g.Id)));
		var targetAssignments = await AsyncExecuter.ToListAsync(
			query.Where(a => a.StandardId == input.TargetClassId));
		var targetBySubjectId = targetAssignments.ToDictionary(a => a.SubjectId);

		var copied = new List<AssignedSubject>();
		var overwritten = new List<AssignedSubject>();
		var skipped = 0;

		foreach (var source in sourceAssignments.OrderBy(a => a.SubjectCode))
		{
			if (targetBySubjectId.TryGetValue(source.SubjectId, out var target))
			{
				if (conflictStrategy == "SKIP")
				{
					skipped++;
					continue;
				}

				ApplyCopiedSubject(source, target, input);
				overwritten.Add(target);
				await assignmentRepository.UpdateAsync(target);
				continue;
			}

			var newAssignment = CreateCopiedSubject(source, input.TargetClassId, input);
			copied.Add(newAssignment);
			targetBySubjectId[source.SubjectId] = newAssignment;
		}

		foreach (var group in sourceElectiveGroups)
		{
			foreach (var component in group.Subjects)
			{
				if (requestedSubjectIds is { Count: > 0 } && !requestedSubjectIds.Contains(component.SubjectId))
				{
					continue;
				}

				if (targetBySubjectId.ContainsKey(component.SubjectId))
				{
					continue;
				}

				var sourceGroupAssignment = sourceAssignments.FirstOrDefault(a =>
					a.ElectiveGroupId == group.Id);
				if (sourceGroupAssignment == null)
				{
					continue;
				}

				var subjectName = component.Subject?.Name;
				var syntheticSource = new AssignedSubject(
					component.SubjectId,
					sourceGroupAssignment.TenantId,
					input.SourceClassId,
					component.SubjectId,
					$"AUTO-{component.SubjectId:N}",
					SubjectStatus.Draft,
					SubjectType.Elective,
					group.Id);

				var newAssignment = CreateCopiedSubject(syntheticSource, input.TargetClassId, input);
				copied.Add(newAssignment);
				targetBySubjectId[component.SubjectId] = newAssignment;
				logger.LogInformation(
					"Expanded missing elective subject {SubjectId} ({SubjectName}) while copying group {ElectiveGroupId}",
					component.SubjectId,
					subjectName,
					group.Id);
			}
		}

		if (copied.Count > 0)
		{
			await assignmentRepository.InsertManyAsync(copied, autoSave: false);
		}

		var changedAssignments = copied.Concat(overwritten).ToList();
		if (changedAssignments.Count > 0)
		{
			await SyncCopiedSubjectsToWeeklySlotAsync(
				input.TargetClassId,
				changedAssignments,
				input.IncludeCurriculumDetails);
		}

		var result = new CopySubjectAssignmentsResultDto
		{
			CopiedCount = copied.Count,
			SkippedCount = skipped,
			OverwrittenCount = overwritten.Count
		};
		result.Message = $"{result.CopiedCount + result.OverwrittenCount} subject allocation(s) copied. {result.SkippedCount} skipped.";

		return result;
	}

	private AssignedSubject CreateCopiedSubject(
		AssignedSubject source,
		Guid targetClassId,
		CopySubjectAssignmentsDto input)
	{
		var target = new AssignedSubject(
			guidGenerator.Create(),
			CurrentTenant.Id,
			targetClassId,
			source.SubjectId,
			source.SubjectCode,
			SubjectStatus.Draft,
			source.SubjectType,
			source.ElectiveGroupId,
			input.IncludeCurriculumDetails ? source.LearningGoals : null,
			input.IncludeCurriculumDetails ? source.Prerequisites : null,
			input.IncludeCurriculumDetails ? source.Description : null,
			input.IncludeCurriculumDetails ? source.WeeklyPeriods : 0,
			input.IncludeCurriculumDetails ? source.DifficultyLevel : DifficultyLevel.Beginner,
			input.IncludeCurriculumDetails ? source.SubjectGroup : null,
			source.IsAiSuggested,
			true);

		ApplyCopiedChildren(source, target, input, preserveExistingTeachers: false);
		target.RecalculateSetupHealth();
		return target;
	}

	private void ApplyCopiedSubject(
		AssignedSubject source,
		AssignedSubject target,
		CopySubjectAssignmentsDto input)
	{
		target.StandardId = input.TargetClassId;
		target.SubjectId = source.SubjectId;
		target.SubjectCode = source.SubjectCode;
		target.SubjectType = source.SubjectType;
		target.ElectiveGroupId = source.ElectiveGroupId;
		target.IsAiSuggested = source.IsAiSuggested;
		target.IsCopiedFromPreviousYear = true;
		target.ChangeStatus(SubjectStatus.Draft);
		target.PublishedAt = null;

		if (input.IncludeCurriculumDetails)
		{
			target.LearningGoals = source.LearningGoals;
			target.Prerequisites = source.Prerequisites;
			target.Description = source.Description;
			target.WeeklyPeriods = source.WeeklyPeriods;
			target.DifficultyLevel = source.DifficultyLevel;
			target.SubjectGroup = source.SubjectGroup;
		}

		ApplyCopiedChildren(source, target, input, preserveExistingTeachers: true);
		target.RecalculateSetupHealth();
	}

	private void ApplyCopiedChildren(
		AssignedSubject source,
		AssignedSubject target,
		CopySubjectAssignmentsDto input,
		bool preserveExistingTeachers)
	{
		if (input.IncludeTeachers)
		{
			target.Teachers.Clear();
			var primaryTeacher = source.Teachers.FirstOrDefault(t => t.TeacherType == SubjectTeacherType.Primary);
			if (primaryTeacher != null)
			{
				target.SetPrimaryTeacher(primaryTeacher.TeacherId);
			}

			var secondaryTeacherIds = source.Teachers
				.Where(t => t.TeacherType == SubjectTeacherType.Secondary)
				.Select(t => t.TeacherId)
				.ToList();
			target.SetSecondaryTeachers(secondaryTeacherIds);
		}
		else if (!preserveExistingTeachers)
		{
			target.Teachers.Clear();
		}

		if (input.IncludeDocuments)
		{
			foreach (var document in target.Documents.Where(d => !d.ChapterId.HasValue).ToList())
			{
				target.Documents.Remove(document);
			}

			foreach (var document in source.Documents.Where(d => !d.ChapterId.HasValue))
			{
				target.AddDocument(guidGenerator.Create(), document.BlobName);
			}
		}

		// Chapters are maintained independently in Syllabus and are never copied with an allocation.
	}

	private async Task SyncCopiedSubjectsToWeeklySlotAsync(
		Guid targetClassId,
		List<AssignedSubject> assignments,
		bool copyWeeklyPeriods)
	{
		var weeklySlot = await weeklyLectureSlotRepository.FindByStandardIdAsync(targetClassId);
		if (weeklySlot == null)
		{
			weeklySlot = new WeeklyLectureSlot(guidGenerator.Create(), CurrentTenant.Id, targetClassId);
			weeklySlot = await weeklyLectureSlotRepository.InsertAsync(weeklySlot, autoSave: true);
		}

		var processedSubjects = new HashSet<Guid>();
		var processedElectives = new HashSet<Guid>();
		foreach (var assignment in assignments)
		{
			var weeklyPeriods = copyWeeklyPeriods ? assignment.WeeklyPeriods : 0;
			if (assignment.SubjectType == SubjectType.Elective && assignment.ElectiveGroupId.HasValue)
			{
				if (!processedElectives.Add(assignment.ElectiveGroupId.Value))
				{
					continue;
				}

				weeklySlot.RemoveSubject(null, assignment.ElectiveGroupId);
				weeklySlot.AddSubject(guidGenerator.Create(), null, assignment.ElectiveGroupId, weeklyPeriods);
			}
			else
			{
				if (!processedSubjects.Add(assignment.SubjectId))
				{
					continue;
				}

				weeklySlot.RemoveSubject(assignment.SubjectId, null);
				weeklySlot.AddSubject(guidGenerator.Create(), assignment.SubjectId, null, weeklyPeriods);
			}
		}

		await weeklyLectureSlotRepository.UpdateAsync(weeklySlot, autoSave: true);
	}
}
