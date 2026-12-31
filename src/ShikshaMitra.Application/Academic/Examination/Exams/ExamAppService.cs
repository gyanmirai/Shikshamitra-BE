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

[RemoteService(false)]
public partial class ExamAppService(
	IExamRepository examRepository,
	IRepository<Subject, Guid> subjectRepository,
	IRepository<ExamType, Guid> examTypeRepository,
	IRepository<Standard, Guid> standardRepository,
	IRepository<EducationMediumStage, Guid> educationMediumStageRepository,
	IRepository<Division, Guid> divisionRepository,
	IRepository<IdentityUser, Guid> identityUserRepository,
	IRepository<AssignedSubject, Guid> assignmentRepository,
	IRepository<ElectiveGroup, Guid> electiveGroupRepository,
	IRepository<StudentElectiveSelection, Guid> studentElectiveSelectionRepository,
	IRepository<ExamMark, Guid> examMarkRepository,
	IRepository<Student, Guid> studentRepository,
	IRepository<StudentEnrollment, Guid> studentEnrollmentRepository,
	IRepository<GradingScale, Guid> gradingScaleRepository,
	IRepository<ExamSubjectDivision, Guid> examSubjectDivisionRepository,
	IRepository<ExamMarksWorkflowState, Guid> examMarksWorkflowStateRepository,
	IRepository<ExamResultHeader, Guid> resultHeaderRepository,
	ExamManager examManager,
	IRepository<ExamSeatAllocation, Guid> examSeatAllocationRepository,
	IRepository<AcademicCalendar, Guid> calendarRepository,
	IRepository<AcademicCalendarDay, Guid> calendarDayRepository,
	IRepository<Employee, Guid> employeeRepository,
	IRepository<TeacherSubjectAllocation, Guid> teacherSubjectAllocationRepository,
	IUserScopeAccessService userScopeAccessService) : ApplicationService, IExamAppService
{
	public async Task<Guid> CreateBasicDetailsAsync(ExamBasicDetailsRequestDto input)
	{
		await EnsureCanAccessClassDivisionsAsync(input.StandardId, input.DivisionIds, input.SubjectIds);
		await EnsureExamClassDivisionsAsync(input.StandardId, input.DivisionIds);
		await EnsureElectiveAssignmentsReadyAsync(input.StandardId, input.DivisionIds, input.SubjectIds);
		await EnsureExamSettingsAvailableForFutureUseAsync(input.ExamTypeId, input.GradingScaleId);

		var exam = examManager.Create(
			input.ExamTypeId,
			input.ExamName,
			input.StandardId,
			input.DivisionIds,
			input.SubjectIds,
			input.GradingScaleId
		);

		await examRepository.InsertAsync(exam);
		return exam.Id;
	}

	public async Task UpdateBasicDetailsAsync(Guid examId, ExamBasicDetailsRequestDto input)
	{
		var exam = await examRepository.GetAsync(examId, includeDetails: true);
		await EnsureCanManageExamAsync(exam);
		EnsureExamSetupEditable(exam);
		await EnsureCanAccessClassDivisionsAsync(input.StandardId, input.DivisionIds, input.SubjectIds);
		await EnsureExamClassDivisionsAsync(input.StandardId, input.DivisionIds);
		await EnsureElectiveAssignmentsReadyAsync(input.StandardId, input.DivisionIds, input.SubjectIds);
		await EnsureExamSettingsAvailableForFutureUseAsync(input.ExamTypeId, input.GradingScaleId);

		examManager.UpdateBasicDetails(
			exam,
			input.ExamName,
			input.ExamTypeId,
			input.StandardId,
			input.DivisionIds,
			input.SubjectIds,
			input.GradingScaleId
		);

		await examRepository.UpdateAsync(exam);
	}

	public async Task<ExamBasicDetailsResponseDto> GetBasicDetailsAsync(Guid examId)
	{
		var exam = await examRepository.GetAsync(examId, includeDetails: true);
		await EnsureCanAccessExamAsync(exam);

		return new ExamBasicDetailsResponseDto
		{
			Id = exam.Id,
			ExamTypeId = exam.ExamTypeId,
			ExamName = exam.ExamName,
			StandardId = exam.StandardId,
			GradingScaleId = exam.GradingScaleId,
			DivisionIds = exam.ExamDivisions.Select(x => x.DivisionId).ToList(),
			SubjectIds = exam.ExamSubjects.Select(x => x.SubjectId).ToList()
		};
	}

	public async Task SaveScheduleAsync(Guid examId, ExamScheduleRequestDto input)
	{
		var exam = await examRepository.GetAsync(examId, includeDetails: true);
		await EnsureCanManageExamAsync(exam);
		EnsureExamSetupEditable(exam);
		await AttachMissingElectiveScheduleSubjectsAsync(exam, input);
		var normalizedSubjects = NormalizeScheduleRows(input.Subjects);
		await ValidateScheduleInputAsync(exam, normalizedSubjects);
		await EnsureScheduleGradingScalesAvailableForFutureUseAsync(input);

		await ValidateScheduleConflictsAsync(examId, exam, normalizedSubjects);

		var schedules = normalizedSubjects.Select(s => (
			s.SubjectId,
			s.ElectiveGroupId,
			s.ExamDate,
			s.StartTime,
			s.EndTime,
			s.TotalMarks,
			s.PassingMarks,
			s.Notes,
			s.GradeScalingId
		)).ToList();

		examManager.SaveSchedule(exam, schedules);

		await examRepository.UpdateAsync(exam);

		if (input.SyncToAcademicCalendar)
		{
			await SyncScheduleToAcademicCalendarAsync(exam, normalizedSubjects);
		}
	}

	public async Task<ExamScheduleResponseDto> GetScheduleAsync(Guid examId)
	{
		var exam = await examRepository.GetAsync(examId, includeDetails: true);
		await EnsureCanAccessExamAsync(exam);

		var subjectIds = exam.ExamSubjects.Select(s => s.SubjectId).Distinct().ToList();

		// Fetch subject Name + Color
		var subjectDict = subjectIds.Count > 0
			? (await subjectRepository.GetListAsync(s => subjectIds.Contains(s.Id))).ToDictionary(s => s.Id)
			: new Dictionary<Guid, Subject>();

		// Case 1: SubjectId is an ElectiveGroupId directly (Combined scheduling mode)
		var directElectiveGroupIds = subjectIds.Where(id => !subjectDict.ContainsKey(id)).ToList();
		var directElectiveGroupDict = directElectiveGroupIds.Count > 0
			? (await electiveGroupRepository.GetListAsync(eg => directElectiveGroupIds.Contains(eg.Id))).ToDictionary(eg => eg.Id)
			: new Dictionary<Guid, ElectiveGroup>();

		// For Case 1 groups, fetch member subjects (name + color only — schedule is on the group row)
		var combinedGroupSubjectsMap = new Dictionary<Guid, List<ExamElectiveGroupSubjectDto>>();
		if (directElectiveGroupDict.Count > 0)
		{
			var groupSubjectAssignments = await assignmentRepository.GetListAsync(
				a => a.StandardId == exam.StandardId && directElectiveGroupIds.Contains(a.ElectiveGroupId!.Value));
			var groupSubjectIds = groupSubjectAssignments.Select(a => a.SubjectId).Distinct().ToList();
			var groupSubjectDict = groupSubjectIds.Count > 0
				? (await subjectRepository.GetListAsync(s => groupSubjectIds.Contains(s.Id))).ToDictionary(s => s.Id)
				: new Dictionary<Guid, Subject>();

			combinedGroupSubjectsMap = groupSubjectAssignments
				.Where(a => a.ElectiveGroupId.HasValue)
				.GroupBy(a => a.ElectiveGroupId!.Value)
				.ToDictionary(
					g => g.Key,
					g => g.Select(a =>
					{
						groupSubjectDict.TryGetValue(a.SubjectId, out var s);
						return new ExamElectiveGroupSubjectDto { SubjectId = a.SubjectId, SubjectName = s?.Name, Color = s?.Color };
					}).ToList()
				);
		}

		// Fetch assignment data for individual-subject rows → SubjectCode + ElectiveGroupId
		var assignedDict = (await assignmentRepository.GetListAsync(
				a => a.StandardId == exam.StandardId && subjectIds.Contains(a.SubjectId)))
			.GroupBy(a => a.SubjectId)
			.ToDictionary(g => g.Key, g => g.First());

		// Elective group metadata for Case 2 (Separate mode)
		var separateElectiveGroupIds = assignedDict.Values
			.Where(a => a.ElectiveGroupId.HasValue)
			.Select(a => a.ElectiveGroupId!.Value)
			.Distinct()
			.ToList();
		var electiveGroupDict = separateElectiveGroupIds.Count > 0
			? (await electiveGroupRepository.GetListAsync(eg => separateElectiveGroupIds.Contains(eg.Id))).ToDictionary(eg => eg.Id)
			: new Dictionary<Guid, ElectiveGroup>();

		var result = new List<ExamScheduleSubjectDto>();

		// ── Case 1: Combined mode (SubjectId = ElectiveGroupId) ────────────────────────────────
		foreach (var s in exam.ExamSubjects.Where(s => directElectiveGroupDict.ContainsKey(s.SubjectId)))
		{
			directElectiveGroupDict.TryGetValue(s.SubjectId, out var eg);
			result.Add(new ExamScheduleSubjectDto
			{
				SubjectId = s.SubjectId,
				SubjectName = null,
				SubjectCode = null,
				Color = null,
				ElectiveGroupId = s.SubjectId,
				ElectiveGroupName = eg?.Name,
				ElectiveGroupColor = eg?.Color,
				ElectiveGroupSubjects = combinedGroupSubjectsMap.GetValueOrDefault(s.SubjectId, []),
				ExamDate = s.ExamDate,
				StartTime = s.StartTime,
				EndTime = s.EndTime,
				TotalMarks = s.TotalMarks,
				PassingMarks = s.PassingMarks,
				Notes = s.Notes,
				GradeScalingId = s.GradeScalingId
			});
		}

		// ── Case 2: Individual subject rows ───────────────────────────────────────────────────
		var individualSubjects = exam.ExamSubjects
			.Where(s => subjectDict.ContainsKey(s.SubjectId))
			.ToList();

		// Case 2a: Separate-mode elective subjects — group by ElectiveGroupId, nest per-subject schedules
		var emittedSubjectIds = new HashSet<Guid>();
		var separateGroups = individualSubjects
			.Where(s => assignedDict.TryGetValue(s.SubjectId, out var a) && a.ElectiveGroupId.HasValue)
			.GroupBy(s => assignedDict[s.SubjectId].ElectiveGroupId!.Value);

		foreach (var group in separateGroups)
		{
			var egId = group.Key;
			electiveGroupDict.TryGetValue(egId, out var eg);

			var scheduledSubjectsById = group.ToDictionary(s => s.SubjectId);
			// The timetable is an exam-scope projection. Student elective selections may contain
			// other peers from the same group, but only ExamSubjects explicitly belong to this exam.
			var groupSubjectIds = group.Select(s => s.SubjectId).ToList();

			var groupSubjects = groupSubjectIds
				.Select(subjectId =>
				{
					subjectDict.TryGetValue(subjectId, out var subject);
					scheduledSubjectsById.TryGetValue(subjectId, out var scheduledSubject);
					return new ExamElectiveGroupSubjectDto
					{
						SubjectId = subjectId,
						SubjectName = subject?.Name,
						Color = subject?.Color,
						ExamDate = scheduledSubject?.ExamDate,
						StartTime = scheduledSubject?.StartTime,
						EndTime = scheduledSubject?.EndTime,
						TotalMarks = scheduledSubject?.TotalMarks,
						PassingMarks = scheduledSubject?.PassingMarks,
						Notes = scheduledSubject?.Notes,
						GradeScalingId = scheduledSubject?.GradeScalingId
					};
				}).ToList();

			result.Add(new ExamScheduleSubjectDto
			{
				SubjectId = egId,
				SubjectName = null,
				SubjectCode = null,
				Color = null,
				ElectiveGroupId = egId,
				ElectiveGroupName = eg?.Name,
				ElectiveGroupColor = eg?.Color,
				ElectiveGroupSubjects = groupSubjects,
				// Group-level schedule fields are null in separate mode — schedules live inside ElectiveGroupSubjects
				ExamDate = null,
				StartTime = null,
				EndTime = null,
				TotalMarks = null,
				PassingMarks = null,
				Notes = null,
				GradeScalingId = null
			});

			foreach (var s in group) emittedSubjectIds.Add(s.SubjectId);
		}

		// Case 2b: Regular (non-elective) subjects
		foreach (var s in individualSubjects.Where(s => !emittedSubjectIds.Contains(s.SubjectId)))
		{
			subjectDict.TryGetValue(s.SubjectId, out var subject);
			assignedDict.TryGetValue(s.SubjectId, out var assigned);
			result.Add(new ExamScheduleSubjectDto
			{
				SubjectId = s.SubjectId,
				SubjectName = subject?.Name,
				SubjectCode = assigned?.SubjectCode,
				Color = subject?.Color,
				ElectiveGroupId = null,
				ElectiveGroupName = null,
				ElectiveGroupColor = null,
				ElectiveGroupSubjects = [],
				ExamDate = s.ExamDate,
				StartTime = s.StartTime,
				EndTime = s.EndTime,
				TotalMarks = s.TotalMarks,
				PassingMarks = s.PassingMarks,
				Notes = s.Notes,
				GradeScalingId = s.GradeScalingId
			});
		}

		return new ExamScheduleResponseDto { Subjects = result };
	}

	[UnitOfWork(true)]
	public async Task AssignRoomsAsync(Guid examId, ExamRoomAssignmentRequestDto input)
	{
		await LazyServiceProvider.LazyGetRequiredService<SeatingNotificationPublication>().LockPublicationAsync(examId);
		var exam = await examRepository.GetAsync(examId, includeDetails: true);
		await EnsureCanManageExamAsync(exam);
		EnsureExamSetupEditable(exam);

		if (!input.IsRoomAssigned)
		{
			var toDelete = exam.ExamSubjects
				.SelectMany(s => s.RoomAssignments)
				.ToList();
			if (toDelete.Count > 0)
				await examSubjectDivisionRepository.DeleteManyAsync(toDelete, autoSave: true);
			return;
		}

		var assignments = await ValidateRoomAssignmentsAsync(exam, input.Subjects);

		examManager.AssignRooms(exam, input.IsRoomAssigned, assignments);

		await examRepository.UpdateAsync(exam);
	}

	public async Task<ExamRoomAssignmentResponseDto> GetRoomAssignmentsAsync(Guid examId)
	{
		var exam = await examRepository.GetAsync(examId, includeDetails: true);
		await EnsureCanAccessExamAsync(exam);

		var roomIds = exam.ExamSubjects.SelectMany(subject => subject.RoomAssignments)
			.SelectMany(assignment => assignment.RoomIds).Distinct().ToArray();
		var roomNames = new Dictionary<Guid, string>();
		if (roomIds.Length > 0)
		{
			var rooms = LazyServiceProvider.LazyGetRequiredService<IRepository<Room, Guid>>();
			var assignedRooms = await AsyncExecuter.ToListAsync((await rooms.GetQueryableAsync())
				.Where(room => room.TenantId == exam.TenantId && Enumerable.Contains(roomIds, room.Id))
				.Select(room => new { room.Id, room.RoomName }));
			roomNames = assignedRooms.ToDictionary(room => room.Id, room => room.RoomName);
		}

		return new ExamRoomAssignmentResponseDto
		{
			IsRoomAssigned = roomIds.Length > 0,
			RoomNames = roomNames,
			Subjects = exam.ExamSubjects.Select(s => new ExamRoomSubjectDto
			{
				SubjectId = s.SubjectId,
				ExamDate = s.ExamDate,
				Divisions = s.RoomAssignments.Select(d => new ExamRoomDivisionDto
				{
					DivisionId = d.DivisionId,
					Capacity = d.Capacity,
					RoomIds = d.RoomIds
				}).ToList()
			}).ToList()
		};
	}

	public async Task<List<ExamSubjectResponseDto>> GetSubjectsAsync(Guid examId)
	{
		var exam = await examRepository.GetAsync(examId, includeDetails: true);
		await EnsureCanAccessExamAsync(exam);

		var examSubjectBySubjectId = exam.ExamSubjects
			.GroupBy(x => x.SubjectId)
			.ToDictionary(group => group.Key, group => group.First());
		var examSubjectIds = examSubjectBySubjectId.Keys.ToList();
		var electiveAssignmentsForExamSubjects = examSubjectIds.Count > 0
			? await assignmentRepository.GetListAsync(a =>
				a.StandardId == exam.StandardId &&
				examSubjectIds.Contains(a.SubjectId) &&
				a.ElectiveGroupId.HasValue)
			: [];
		var electiveGroupIds = electiveAssignmentsForExamSubjects
			.Select(a => a.ElectiveGroupId!.Value)
			.Distinct()
			.ToList();
		var electiveGroupAssignments = electiveGroupIds.Count > 0
			? await assignmentRepository.GetListAsync(a =>
				a.StandardId == exam.StandardId &&
				a.ElectiveGroupId.HasValue &&
				electiveGroupIds.Contains(a.ElectiveGroupId.Value))
			: [];
		var assignmentBySubjectId = electiveGroupAssignments
			.Concat(electiveAssignmentsForExamSubjects)
			.GroupBy(a => a.SubjectId)
			.ToDictionary(group => group.Key, group => group.First());
		var electiveGroupById = electiveGroupIds.Count > 0
			? (await electiveGroupRepository.GetListAsync(g => electiveGroupIds.Contains(g.Id))).ToDictionary(g => g.Id)
			: new Dictionary<Guid, ElectiveGroup>();

		var orderedSubjectIds = new List<Guid>();
		foreach (var examSubject in exam.ExamSubjects)
		{
			if (assignmentBySubjectId.TryGetValue(examSubject.SubjectId, out var assignment) &&
				assignment.ElectiveGroupId.HasValue)
			{
				orderedSubjectIds.AddRange(electiveGroupAssignments
					.Where(a => a.ElectiveGroupId == assignment.ElectiveGroupId)
					.OrderBy(a => a.SubjectCode)
					.Select(a => a.SubjectId));
			}
			else
			{
				orderedSubjectIds.Add(examSubject.SubjectId);
			}
		}

		orderedSubjectIds = orderedSubjectIds.Distinct().ToList();
		var subjects = orderedSubjectIds.Count > 0
			? await subjectRepository.GetListAsync(x => orderedSubjectIds.Contains(x.Id))
			: [];
		var subjectDict = subjects.ToDictionary(x => x.Id, x => x);

		return orderedSubjectIds.Select(subjectId =>
		{
			var subject = subjectDict.GetValueOrDefault(subjectId);
			examSubjectBySubjectId.TryGetValue(subjectId, out var examSubject);
			assignmentBySubjectId.TryGetValue(subjectId, out var assignment);
			var electiveGroup = assignment?.ElectiveGroupId.HasValue == true
				? electiveGroupById.GetValueOrDefault(assignment.ElectiveGroupId.Value)
				: null;

			return new ExamSubjectResponseDto
			{
				ExamSubjectId = examSubject?.Id ?? Guid.Empty,
				SubjectId = subjectId,
				SubjectName = subject?.Name,
				SubjectColor = subject?.Color,
				SubjectCode = assignment?.SubjectCode,
				ElectiveGroupId = assignment?.ElectiveGroupId,
				ElectiveGroupName = electiveGroup?.Name,
				ElectiveGroupColor = electiveGroup?.Color,
				Notes = examSubject?.Notes,
				ExamDate = examSubject?.ExamDate,
				StartTime = examSubject?.StartTime,
				EndTime = examSubject?.EndTime,
				TotalMarks = examSubject?.TotalMarks,
				PassingMarks = examSubject?.PassingMarks
			};
		}).ToList();
	}

	public async Task<List<QuestionPaperExamLookupDto>> GetQuestionPaperLookupAsync(QuestionPaperExamLookupInput input)
	{
		if (input.StandardId == Guid.Empty || input.SubjectId == Guid.Empty)
		{
			return [];
		}

		// Exam does not persist AcademicYearId. Its scope is determined by the
		// selected standard's education medium. AcademicYearId is still part of
		// the public lookup contract because it is the context sent by the
		// question-paper wizard.
		var academicMediumId = await GetAcademicMediumIdForStandardAsync(input.StandardId);

		var schedulableSubjectIds = new HashSet<Guid> { input.SubjectId };
		var electiveGroupIdsBySubject = await GetElectiveGroupIdsBySubjectAsync(input.StandardId, [input.SubjectId]);
		if (electiveGroupIdsBySubject.TryGetValue(input.SubjectId, out var electiveGroupId))
		{
			schedulableSubjectIds.Add(electiveGroupId);
		}

		var examQuery = await examRepository.WithDetailsAsync();
		var standardQuery = await standardRepository.GetQueryableAsync();
		var stageQuery = await educationMediumStageRepository.GetQueryableAsync();
		var examTypeQuery = await examTypeRepository.GetQueryableAsync();

		var query = from exam in examQuery
					join standard in standardQuery on exam.StandardId equals standard.Id
					join stage in stageQuery on standard.EducationMediumStageId equals stage.Id
					join examType in examTypeQuery on exam.ExamTypeId equals examType.Id
					where stage.EducationMediumId == academicMediumId &&
						exam.StandardId == input.StandardId &&
						exam.ExamSubjects.Any(subject =>
							schedulableSubjectIds.Contains(subject.SubjectId) &&
							subject.ExamDate.HasValue &&
							subject.StartTime.HasValue &&
							subject.EndTime.HasValue)
					select new { exam, standard, stage, examType };

		var scope = await userScopeAccessService.GetCurrentUserScopeAsync();
		var rows = await AsyncExecuter.ToListAsync(query.OrderBy(x => x.exam.ExamName));
		var primaryTeacherSubjects = await GetCurrentPrimaryTeacherSubjectIdsByStandardAsync(
			rows.Select(row => row.exam.StandardId).Distinct().ToList());
		rows = rows
			.Where(row =>
				CanAccessExam(row.exam, row.standard, row.stage, scope) ||
				PrimaryTeacherCanAccessExam(row.exam, primaryTeacherSubjects))
			.ToList();

		var utcNow = Clock.Now;
		return rows
			.Where(row => GetEffectiveScheduleStatus(row.exam, utcNow) != ExamStatus.Completed)
			.SelectMany(row => row.exam.ExamSubjects
				.Where(subject =>
					schedulableSubjectIds.Contains(subject.SubjectId) &&
					subject.ExamDate.HasValue &&
					subject.StartTime.HasValue &&
					subject.EndTime.HasValue)
				.Select(subject => new QuestionPaperExamLookupDto
				{
					ExamId = row.exam.Id,
					ExamSubjectId = subject.Id,
					ExamName = row.exam.ExamName,
					StandardId = row.exam.StandardId,
					SubjectId = input.SubjectId,
					ExamTypeName = row.examType.Name,
					ExamDate = subject.ExamDate!.Value,
					StartTime = subject.StartTime,
					EndTime = subject.EndTime,
					TotalMarks = subject.TotalMarks,
					PassingMarks = subject.PassingMarks,
					Status = GetEffectiveScheduleStatus(row.exam, utcNow)
				}))
			.OrderBy(row => row.ExamDate)
			.ThenBy(row => row.StartTime)
			.ThenBy(row => row.ExamName)
			.ToList();
	}

	public async Task DeleteAsync(Guid examId)
	{
		var exam = await examRepository.GetAsync(examId, includeDetails: true);
		await EnsureCanManageExamAsync(exam);

		if (exam.Status != ExamStatus.Pending)
		{
			throw new UserFriendlyException("Completed exams cannot be deleted");
		}

		// Block deletion if the exam is in use
		var usageParts = new System.Collections.Generic.List<string>();

		var marksCount = await examMarkRepository.CountAsync(m => m.ExamId == examId);
		if (marksCount > 0)
			usageParts.Add($"{marksCount} exam mark(s)");

		var workflowStateCount = await examMarksWorkflowStateRepository.CountAsync(w => w.ExamId == examId);
		if (workflowStateCount > 0)
			usageParts.Add($"{workflowStateCount} exam marks workflow state(s)");

		var seatAllocationCount = await examSeatAllocationRepository.CountAsync(s => s.ExamId == examId);
		if (seatAllocationCount > 0)
			usageParts.Add($"{seatAllocationCount} seat allocation(s)");

		if (usageParts.Count > 0)
		{
			throw new BusinessException(ExamErrorCodes.ExamIsInUse)
				.WithData("message", $"Cannot delete exam '{exam.ExamName}' because it is in use: {string.Join(", ", usageParts)}. Please remove these usages first.");
		}

		await examRepository.DeleteAsync(exam);
	}

	[UnitOfWork(true)]
	public async Task ChangeStatusAsync(Guid examId, ExamStatus status)
	{
		var seating = status == ExamStatus.Published ? LazyServiceProvider.LazyGetRequiredService<SeatingNotificationPublication>() : null;
		if (seating != null) await seating.LockPublicationAsync(examId);
		var exam = await examRepository.GetAsync(examId, includeDetails: true);
		await EnsureCanManageExamAsync(exam);
		await EnsureValidExamStatusTransitionAsync(exam, status);
		var publish = exam.Status == ExamStatus.Pending && status == ExamStatus.Published;
		exam.ChangeStatus(status);
		if (publish) ExamTimetablePublication.MarkReleased(exam);
		await examRepository.UpdateAsync(exam, autoSave: publish);
		if (publish)
		{
			await LazyServiceProvider.LazyGetRequiredService<ExamTimetablePublication>().CaptureAsync(exam, CurrentUser.Id);
			await seating!.CaptureAsync(exam.Id, CurrentUser.Id);
		}
	}
}
