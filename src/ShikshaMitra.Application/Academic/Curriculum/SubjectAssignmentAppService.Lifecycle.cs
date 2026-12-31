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
	[UnitOfWork(true)]
	[Authorize(EditPermission)]
	public virtual async Task<SubjectAssignmentDto?> UpdateAsync(
		Guid assignmentId,
		Guid academicMediumId,
		CreateUpdateSubjectAssignmentDto input
	)
	{
		// 1. Identify the group being updated (with navigation properties loaded)
		var baseQuery = await assignmentRepository.WithDetailsAsync(a => a.Teachers, a => a.Documents);

		var existingEntity = await AsyncExecuter.FirstOrDefaultAsync(
			baseQuery.Where(a => a.Id == assignmentId)
		) ?? throw new Volo.Abp.Domain.Entities.EntityNotFoundException(typeof(AssignedSubject), assignmentId);
		await EnsureCurrentUserCanAccessAssignmentAsync(existingEntity, operation: "subject-assignment-update");

		List<AssignedSubject> existingGroup;

		if (existingEntity.ElectiveGroupId.HasValue)
		{
			existingGroup = await AsyncExecuter.ToListAsync(
				baseQuery.Where(x => x.ElectiveGroupId == existingEntity.ElectiveGroupId && x.StandardId == existingEntity.StandardId)
			);
		}
		else
		{
			existingGroup = new List<AssignedSubject> { existingEntity };
		}

		NormalizeUnifiedTeacherAssignments(input.Subjects, existingGroup);
		EnsureSubjectAssignmentInputIsConsistent(input);
		await EnsureNewTeacherAssignmentsAreActiveAsync(input.Subjects, existingGroup);
		await EnsureTeachersBelongToClassAsync(existingEntity.StandardId, input.Subjects);

		// 2. Process updates
		// We match existing subjects with input subjects by SubjectId
		var subjectsToDelete = new List<AssignedSubject>();
		var teacherChanges = new List<SubjectTeacherChange>();
		var notices = new List<CurriculumNoticeCapture>();
		var canNotify = await subjectNotifications.CanRecordAsync();
		var processedSubjectIds = new HashSet<Guid>();
		await EnsureSubjectsAreNotAlreadyAssignedAsync(
			input.ClassId,
			input.Subjects.Select(s => s.SubjectId),
			existingGroup.Select(a => a.Id));

		foreach (var inputSubject in input.Subjects)
		{
			processedSubjectIds.Add(inputSubject.SubjectId);
			var existingSubject = existingGroup.FirstOrDefault(x => x.SubjectId == inputSubject.SubjectId);

			if (existingSubject != null)
			{
				await EnsureTeacherRemovalAllowedAsync(existingSubject, inputSubject);
				var before = SubjectAllocationNotification.Before(existingSubject);
				var previousPrimaryTeacherId = existingSubject.Teachers
					.FirstOrDefault(teacher => teacher.TeacherType == SubjectTeacherType.Primary)?.TeacherId;
				var previousStandardId = existingSubject.StandardId;

				// Update existing
				existingSubject.SubjectCode = inputSubject.SubjectCode ?? existingSubject.SubjectCode;
				existingSubject.LearningGoals = inputSubject.LearningGoal;
				existingSubject.Prerequisites = inputSubject.Prerequisites;
				existingSubject.Description = inputSubject.Description;
				existingSubject.ChangeStatus(input.Status);
				existingSubject.StandardId = input.ClassId;
				existingSubject.WeeklyPeriods = inputSubject.WeeklyPeriods;
				existingSubject.DifficultyLevel = inputSubject.DifficultyLevel;
				existingSubject.SubjectGroup = inputSubject.SubjectGroup;
				existingSubject.ClearCopiedFromPreviousYearMarker();

				// Update Teachers
				if (inputSubject.PrimaryTeacherId.HasValue)
				{
					existingSubject.SetPrimaryTeacher(inputSubject.PrimaryTeacherId.Value);
				}
				else
				{
					existingSubject.RemovePrimaryTeacher();
				}
				if (inputSubject.SecondaryTeacherIds != null)
				{
					existingSubject.SetSecondaryTeachers(inputSubject.SecondaryTeacherIds);
				}

				// Update documents: clear and re-add
				if (inputSubject.Documents != null)
				{
					existingSubject.Documents.Clear();
					foreach (var doc in inputSubject.Documents)
					{
						existingSubject.AddDocument(guidGenerator.Create(), doc);
					}
				}

				existingSubject.ElectiveGroupId = inputSubject.ElectiveGroupId;
				existingSubject.SubjectType = (inputSubject.ElectiveGroupId == null || inputSubject.ElectiveGroupId == Guid.Empty)
					? SubjectType.Core : SubjectType.Elective;

				existingSubject.RecalculateSetupHealth();
				if (previousStandardId == existingSubject.StandardId)
				{
					teacherChanges.Add(new SubjectTeacherChange(existingSubject, previousPrimaryTeacherId));
				}
				SubjectAllocationNotification.Record(notices, existingSubject, before, capture: canNotify);
				await assignmentRepository.UpdateAsync(existingSubject);
			}
			else
			{
				// Create new in this group
				var newSubject = new AssignedSubject(
					guidGenerator.Create(),
					CurrentTenant.Id,
					input.ClassId,
					inputSubject.SubjectId,
					inputSubject.SubjectCode,
					input.Status,
					(inputSubject.ElectiveGroupId == Guid.Empty || inputSubject.ElectiveGroupId == null) ? SubjectType.Core : SubjectType.Elective,
					inputSubject.ElectiveGroupId,
					inputSubject.LearningGoal,
					inputSubject.Prerequisites,
					inputSubject.Description,
					inputSubject.WeeklyPeriods,
					inputSubject.DifficultyLevel,
					inputSubject.SubjectGroup
				);

				if (inputSubject.PrimaryTeacherId.HasValue)
					newSubject.SetPrimaryTeacher(inputSubject.PrimaryTeacherId.Value);

				if (inputSubject.SecondaryTeacherIds != null)
					newSubject.SetSecondaryTeachers(inputSubject.SecondaryTeacherIds);

				if (inputSubject.Documents != null)
				{
					foreach (var doc in inputSubject.Documents)
					{
						newSubject.AddDocument(guidGenerator.Create(), doc);
					}
				}

				newSubject.RecalculateSetupHealth();
				await EnsureCurrentUserCanAccessAssignmentAsync(newSubject, operation: "subject-assignment-create");
				SubjectAllocationNotification.Record(notices, newSubject, null, capture: canNotify);
				await assignmentRepository.InsertAsync(newSubject);
				existingGroup.Add(newSubject); // Add to local list for return mapping
			}
		}

		var affectedTimetables = await teacherReassignmentManager.SynchronizeAsync(teacherChanges);

		// 3. Delete removed subjects
		foreach (var subject in existingGroup)
		{
			if (!processedSubjectIds.Contains(subject.SubjectId))
			{
				await EnsureAssignmentRemovalAllowedAsync(subject);
				SubjectAllocationNotification.Record(notices, subject, SubjectAllocationNotification.Before(subject), deleting: true, capture: canNotify);
				await assignmentRepository.DeleteAsync(subject);
			}
		}
		await timetableNotifications.CaptureReassignmentsAsync(affectedTimetables, CurrentUser.Id);
		await subjectNotifications.CaptureAsync(notices, CurrentUser.Id);

		// Re-fetch or use modified list.
		// Since we modified existingGroup in memory (for updates) and adding new ones,
		// wait, new ones were added to repo, but we need to include them in response.
		// Let's re-fetch to be safe and accurate, or construct response manually.
		// Since we might have deleted the one with 'assignmentId', we return the updated group.
		// If 'assignmentId' was deleted, what ID do we return?
		// The controller returns the DTO. The DTO Id is usually the first one.

		// If all deleted?
		if (processedSubjectIds.Count == 0) return null; // Should not happen due to validation

		// Re-fetch the group based on any of the surviving IDs or the new configuration
		// If we switched from Core to Elective or vice versa, logic holds.

		// For response, we can just use GetList logic behavior for this group.
		// But to be fast, let's map what we have if we tracked it well.
		// Safest is to Refetch using one of the current IDs.
		var representativeId = existingGroup.FirstOrDefault(x => processedSubjectIds.Contains(x.SubjectId))?.Id
			?? existingGroup.LastOrDefault()?.Id; // Fallback

		if (representativeId.HasValue)
		{
			return await GetAsync(representativeId.Value);
		}

		return null;
	}

	[UnitOfWork(true)]
	[Authorize(EditPermission)]
	public async Task ChangeStatusAsync(Guid assignmentId, ChangeStatusRequestDto input)
	{
		var query = await assignmentRepository.WithDetailsAsync(a => a.Teachers, a => a.Documents, a => a.Chapters, a => a.Subject);
		var assignment = await AsyncExecuter.FirstOrDefaultAsync(query.Where(a => a.Id == assignmentId))
			?? throw new BusinessException("SubjectAssignment:NotFound").WithData("AssignmentId", assignmentId);
		await EnsureCurrentUserCanAccessAssignmentAsync(assignment, operation: "subject-assignment-status");

		if (!Enum.IsDefined(typeof(SubjectStatus), input.Status))
		{
			throw new UserFriendlyException("Invalid status value");
		}

		var status = (SubjectStatus) input.Status;
		var assignments = assignment.ElectiveGroupId.HasValue
			? await AsyncExecuter.ToListAsync(query.Where(a =>
				a.StandardId == assignment.StandardId &&
				a.ElectiveGroupId == assignment.ElectiveGroupId))
			: new List<AssignedSubject> { assignment };

		foreach (var groupAssignment in assignments)
		{
			EnsureSubjectAssignmentStatusTransitionAllowed(groupAssignment, status);
		}

		if (status == SubjectStatus.Published)
		{
			await SynchronizeWeeklyPeriodsAndRecalculateHealthAsync(assignments, assignment.StandardId);
			foreach (var groupAssignment in assignments)
			{
				EnsureSubjectAssignmentReadyToPublish(groupAssignment);
			}
		}

		var notices = new List<CurriculumNoticeCapture>();
		var canNotify = await subjectNotifications.CanRecordAsync();
		foreach (var groupAssignment in assignments)
		{
			var before = SubjectAllocationNotification.Before(groupAssignment);
			groupAssignment.ChangeStatus(status);
			if (status == SubjectStatus.Published)
			{
				groupAssignment.PublishedAt = DateTimeOffset.UtcNow;
				groupAssignment.ClearCopiedFromPreviousYearMarker();
			}
			SubjectAllocationNotification.Record(notices, groupAssignment, before, capture: canNotify);
		}

		await assignmentRepository.UpdateManyAsync(assignments, autoSave: true);
		await subjectNotifications.CaptureAsync(notices, CurrentUser.Id);
	}

	[UnitOfWork(true)]
	[Authorize(EditPermission)]
	public async Task<PublishResponseDto> PublishAsync(List<Guid> assignmentIds)
	{
		if (assignmentIds == null || assignmentIds.Count == 0)
		{
			throw new BusinessException("SubjectAssignment:PublishSelectionRequired");
		}

		try
		{
			var distinctAssignmentIds = assignmentIds.Distinct().ToList();
			var query = await assignmentRepository.WithDetailsAsync(a => a.Teachers, a => a.Documents, a => a.Chapters, a => a.Subject);
			var assignments = await AsyncExecuter.ToListAsync(query.Where(a => distinctAssignmentIds.Contains(a.Id)));

			if (assignments.Count != distinctAssignmentIds.Count)
			{
				throw new BusinessException("SubjectAssignment:NotFound")
					.WithData("AssignmentIds", JsonSerializer.Serialize(assignmentIds));
			}

			foreach (var assignment in assignments)
			{
				await EnsureCurrentUserCanAccessAssignmentAsync(assignment, operation: "subject-assignment-publish");
			}

			foreach (var classGroup in assignments.GroupBy(a => a.StandardId))
			{
				await SynchronizeWeeklyPeriodsAndRecalculateHealthAsync(classGroup.ToList(), classGroup.Key);
			}

			var notices = new List<CurriculumNoticeCapture>();
			var canNotify = await subjectNotifications.CanRecordAsync();
			foreach (var assignment in assignments)
			{
				var before = SubjectAllocationNotification.Before(assignment);
				EnsureSubjectAssignmentStatusTransitionAllowed(assignment, SubjectStatus.Published);
				EnsureSubjectAssignmentReadyToPublish(assignment);
				assignment.ChangeStatus(SubjectStatus.Published);
				assignment.PublishedAt = DateTimeOffset.UtcNow;
				assignment.ClearCopiedFromPreviousYearMarker();
				SubjectAllocationNotification.Record(notices, assignment, before, capture: canNotify);
			}

			await assignmentRepository.UpdateManyAsync(assignments, autoSave: true);
			await subjectNotifications.CaptureAsync(notices, CurrentUser.Id);

			return new PublishResponseDto
			{
				Id = assignments.First().Id,
				Status = SubjectStatus.Published,
				PublishedAt = DateTime.UtcNow
			};
		}
		catch (BusinessException)
		{
			throw;
		}
		catch (Exception ex)
		{
			logger.LogError(ex, "Failed to publish assignments");
			throw new UserFriendlyException("Failed to publish assignments.");
		}
	}

	[UnitOfWork(true)]
	[Authorize(DeletePermission)]
	public async Task DeleteAsync(Guid assignmentId)
	{
		var assignment = await ReadAssignmentWithTeachersAsync(assignmentId);
		await EnsureCurrentUserCanAccessAssignmentAsync(assignment, operation: "subject-assignment-delete");

		List<AssignedSubject> groupAssignments;
		if (assignment.ElectiveGroupId.HasValue)
		{
			groupAssignments = await ReadGroupWithTeachersAsync(a =>
				a.ElectiveGroupId == assignment.ElectiveGroupId && a.StandardId == assignment.StandardId
			);
		}
		else
		{
			groupAssignments = new List<AssignedSubject> { assignment };
		}

		var subjectIds = groupAssignments.Select(a => a.SubjectId).ToList();

		var usageParts = await GetAssignmentUsagePartsAsync(
			assignment.StandardId,
			subjectIds,
			assignment.ElectiveGroupId,
			groupAssignments.Sum(a => a.Chapters.Count));

		if (usageParts.Count > 0 || groupAssignments.Any(a => a.Status == SubjectStatus.Published))
		{
			foreach (var groupAssignment in groupAssignments) await EnsureAssignmentRemovalAllowedAsync(groupAssignment);
			var canNotify = await subjectNotifications.CanRecordAsync(deletion: true);
			await ArchiveAndNotifyAsync(groupAssignments, canNotify);
			return;
		}

		await assignmentRepository.DeleteManyAsync(groupAssignments, autoSave: true);

		var weeklySlot = await weeklyLectureSlotRepository.FindByStandardIdAsync(assignment.StandardId);
		if (weeklySlot != null)
		{
			weeklySlot.RemoveSubject(assignment.SubjectId, assignment.ElectiveGroupId);
			await weeklyLectureSlotRepository.UpdateAsync(weeklySlot, autoSave: true);
		}
	}
}
