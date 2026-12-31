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

/// <summary>
/// Application service for Subject Assignment operations
/// </summary>
[RemoteService(IsEnabled = false)]
public partial class SubjectAssignmentAppService(
	IRepository<AssignedSubject, Guid> assignmentRepository,
	IRepository<Subject, Guid> subjectRepository,
	IRepository<ElectiveGroup, Guid> electiveGroupRepository,
	IGuidGenerator guidGenerator,
	IIdentityUserRepository userRepository,
	IRepository<IdentityUser, Guid> identityUserQueryRepository,
	ILogger<SubjectAssignmentAppService> logger,
	IWeeklyLectureSlotRepository weeklyLectureSlotRepository,
	ITimetableRepository timetableRepository,
	IUserScopeAccessService userScopeAccessService,
	IRepository<Exam, Guid> examRepository,
	IRepository<HomeworkAssignmentEntity, Guid> homeworkRepository,
	IRepository<AssignmentEntity, Guid> learningTaskAssignmentRepository,
	IRepository<LessonPlan, Guid> lessonPlanRepository,
	IRepository<TeacherDiary, Guid> teacherDiaryRepository,
	IClassTeacherAccessService classTeacherAccessService,
	IRepository<Division, Guid> divisionRepository,
	IRepository<Employee, Guid> employeeRepository,
	IRepository<TeacherSubjectAllocation, Guid> teacherSubjectAllocationRepository,
	IReportingManagerAccessService reportingManagerAccessService,
	SubjectTeacherReassignmentManager teacherReassignmentManager,
	SubjectScheduleBreakdownQueryService scheduleBreakdownQueryService,
	SubjectAssignmentTeacherEligibilityManager teacherEligibilityManager,
	SubjectAssignmentScopeAccess assignmentScope,
	TimetableNotificationDelivery timetableNotifications,
	SubjectAllocationNotification subjectNotifications
) : ApplicationService, ISubjectAssignmentAppService
{
	private const string EditPermission = ShikshaMitraSubmodulePermissions.Academics.CurriculumManagement_SubjectAssignment.Add;
	private const string DeletePermission = ShikshaMitraSubmodulePermissions.Academics.CurriculumManagement_SubjectAssignment.Delete;

	[Authorize(EditPermission)]
	[UnitOfWork(true)]
	public async Task CreateAsync(
		Guid academicMediumId,
		CreateUpdateSubjectAssignmentDto createSubjectAssignmentDto
	)
	{
		try
		{
			NormalizeUnifiedTeacherAssignments(createSubjectAssignmentDto.Subjects, []);
			EnsureSubjectAssignmentInputIsConsistent(createSubjectAssignmentDto);
			await EnsureNewTeacherAssignmentsAreActiveAsync(createSubjectAssignmentDto.Subjects, []);
			await EnsureSubjectsAreNotAlreadyAssignedAsync(
				createSubjectAssignmentDto.ClassId,
				createSubjectAssignmentDto.Subjects.Select(s => s.SubjectId),
				Array.Empty<Guid>());

			var assignedSubjects = new List<AssignedSubject>();
			var notices = new List<CurriculumNoticeCapture>();
			foreach (var subject in createSubjectAssignmentDto.Subjects)
			{
				var assignedSubject =
					new AssignedSubject(
						guidGenerator.Create(),
						CurrentTenant.Id,
						createSubjectAssignmentDto.ClassId,
						subject.SubjectId,
						subject.SubjectCode,
						createSubjectAssignmentDto.Status,
						(subject.ElectiveGroupId == Guid.Empty || subject.ElectiveGroupId == null) ? SubjectType.Core : SubjectType.Elective,
						subject.ElectiveGroupId,
						subject.LearningGoal,
						subject.Prerequisites,
						subject.Description,
						subject.WeeklyPeriods,
						subject.DifficultyLevel,
						subject.SubjectGroup,
						subject.IsAiSuggested,
						subject.IsCopiedFromPreviousYear
					);

				if (subject.PrimaryTeacherId != null)
				{
					assignedSubject.SetPrimaryTeacher(subject.PrimaryTeacherId.Value);
				}

				if (subject.SecondaryTeacherIds != null)
				{
					assignedSubject.SetSecondaryTeachers(subject.SecondaryTeacherIds);
				}

				// Set documents
				if (subject.Documents != null && subject.Documents.Any())
				{
					foreach (var document in subject.Documents)
					{
						assignedSubject.AddDocument(
								guidGenerator.Create(),
								document
						);
					}
				}

				assignedSubject.RecalculateSetupHealth();
				await EnsureCurrentUserCanAccessAssignmentAsync(
					assignedSubject,
					operation: "subject-assignment-create", academicMediumId);
				assignedSubjects.Add(assignedSubject);
			}

			await EnsureTeachersBelongToClassAsync(createSubjectAssignmentDto.ClassId, createSubjectAssignmentDto.Subjects);
			if (createSubjectAssignmentDto.Status == SubjectStatus.Published && await subjectNotifications.CanRecordAsync())
				foreach (var assignment in assignedSubjects) SubjectAllocationNotification.Record(notices, assignment, null);
			await assignmentRepository.InsertManyAsync(assignedSubjects, autoSave: true);

			// Auto-add new subjects to the weekly lecture slot for this class (with 0 weekly lectures).
			// If no slot exists yet, create one first.
			var weeklySlot = await weeklyLectureSlotRepository.FindByStandardIdAsync(
				createSubjectAssignmentDto.ClassId
			);
			if (weeklySlot == null)
			{
				weeklySlot = new WeeklyLectureSlot(
					guidGenerator.Create(),
					CurrentTenant.Id,
					createSubjectAssignmentDto.ClassId
				);
				weeklySlot = await weeklyLectureSlotRepository.InsertAsync(weeklySlot, autoSave: true);
			}

			var existingSubjectIds = weeklySlot.Subjects
				.Where(s => s.SubjectId.HasValue)
				.Select(s => s.SubjectId!.Value)
				.ToHashSet();
			var existingElectiveIds = weeklySlot.Subjects
				.Where(s => s.ElectiveGroupId.HasValue)
				.Select(s => s.ElectiveGroupId!.Value)
				.ToHashSet();

			var addedElectiveGroups = new HashSet<Guid>();
			var anyAdded = false;

			foreach (var assigned in assignedSubjects)
			{
				if (assigned.SubjectType == SubjectType.Elective && assigned.ElectiveGroupId.HasValue)
				{
					var egId = assigned.ElectiveGroupId.Value;
					if (!existingElectiveIds.Contains(egId) && addedElectiveGroups.Add(egId))
					{
						weeklySlot.AddSubject(guidGenerator.Create(), null, egId, 0);
						existingElectiveIds.Add(egId);
						anyAdded = true;
					}
				}
				else
				{
					if (!existingSubjectIds.Contains(assigned.SubjectId))
					{
						weeklySlot.AddSubject(guidGenerator.Create(), assigned.SubjectId, null, 0);
						existingSubjectIds.Add(assigned.SubjectId);
						anyAdded = true;
					}
				}
			}

			if (anyAdded)
				await weeklyLectureSlotRepository.UpdateAsync(weeklySlot, autoSave: true);
			await subjectNotifications.CaptureAsync(notices, CurrentUser.Id);
		}
		catch (BusinessException)
		{
			throw;
		}
		catch (Exception ex)
		{
			logger.LogError(ex, "Failed to create subject assignment");
			throw new UserFriendlyException(
				"Failed to create subject assignment. Please try again later."
			);
		}
	}
}
