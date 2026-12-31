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
	/// <summary>
	/// Validates that no subject in the incoming schedule overlaps in time with any
	/// subject already scheduled in another exam for the same class and a shared division.
	/// Also detects exact-duplicate subject schedules (same subject, same time slot).
	/// </summary>
	private static void EnsureExamSetupEditable(Exam exam)
	{
		if (exam.Status != ExamStatus.Pending)
		{
			throw new UserFriendlyException("Published or completed exams cannot be edited. Create a correction workflow before changing setup, schedule, or rooms.");
		}
	}

	private async Task EnsureExamSettingsAvailableForFutureUseAsync(Guid examTypeId, Guid? gradingScaleId)
	{
		var examType = await examTypeRepository.FindAsync(examTypeId);
		if (examType == null || !IsSettingAvailableForFutureUse(examType.Status))
		{
			throw new BusinessException("AC:Exam:SettingsUnavailable")
				.WithData("message", "Selected exam type is archived or inactive and cannot be used for new exam setup.")
				.WithData("ExamTypeId", examTypeId);
		}

		if (!gradingScaleId.HasValue)
		{
			throw new BusinessException("ShikshaMitra.Exam:GradingScaleRequired")
				.WithData("ExamTypeId", examTypeId);
		}

		var gradingScale = await gradingScaleRepository.FindAsync(gradingScaleId.Value);
		if (gradingScale == null || !IsSettingAvailableForFutureUse(gradingScale.Status))
		{
			throw new BusinessException("AC:Exam:SettingsUnavailable")
				.WithData("message", "Selected grading scale is archived or inactive and cannot be used for new exam setup.")
				.WithData("GradingScaleId", gradingScaleId.Value);
		}
	}

	private async Task EnsureScheduleGradingScalesAvailableForFutureUseAsync(ExamScheduleRequestDto input)
	{
		var gradingScaleIds = input.Subjects
			.Where(subject => subject.GradeScalingId.HasValue)
			.Select(subject => subject.GradeScalingId!.Value)
			.Distinct()
			.ToList();

		if (gradingScaleIds.Count == 0)
		{
			return;
		}

		var gradingScales = await gradingScaleRepository.GetListAsync(scale => gradingScaleIds.Contains(scale.Id));
		var availableScaleIds = gradingScales
			.Where(scale => IsSettingAvailableForFutureUse(scale.Status))
			.Select(scale => scale.Id)
			.ToHashSet();

		var unavailableScaleId = gradingScaleIds.FirstOrDefault(id => !availableScaleIds.Contains(id));
		if (unavailableScaleId != Guid.Empty)
		{
			throw new BusinessException("AC:Exam:SettingsUnavailable")
				.WithData("message", "Selected subject grading scale is archived or inactive and cannot be used for new exam scheduling.")
				.WithData("GradingScaleId", unavailableScaleId);
		}
	}

	private static bool IsSettingAvailableForFutureUse(SettingStatus status)
	{
		return status is SettingStatus.Active or SettingStatus.SystemDefault;
	}

	private async Task EnsureValidExamStatusTransitionAsync(Exam exam, ExamStatus requestedStatus)
	{
		if (!Enum.IsDefined(requestedStatus) || requestedStatus == ExamStatus.Ongoing)
		{
			throw new BusinessException("ShikshaMitra.Exam:InvalidStatus");
		}

		if (exam.Status == requestedStatus)
		{
			return;
		}

		switch (exam.Status, requestedStatus)
		{
			case (ExamStatus.Pending, ExamStatus.Published):
				await EnsureExamReadyToPublishAsync(exam);
				break;
			case (ExamStatus.Published, ExamStatus.Completed):
				await EnsureExamReadyToCompleteAsync(exam);
				break;
			default:
				throw new BusinessException("ShikshaMitra.Exam:InvalidStatusTransition")
					.WithData("CurrentStatus", exam.Status)
					.WithData("RequestedStatus", requestedStatus);
		}
	}

	private async Task EnsureExamReadyToPublishAsync(Exam exam)
	{
		var examType = await examTypeRepository.GetAsync(exam.ExamTypeId);

		if (exam.ExamDivisions.Count == 0)
		{
			throw new BusinessException("ShikshaMitra.Exam:DivisionRequired");
		}

		if (exam.ExamSubjects.Count == 0)
		{
			throw new BusinessException("ShikshaMitra.Exam:SubjectRequired");
		}

		var electiveGroupBySubjectId = await GetElectiveGroupIdsBySubjectAsync(
			exam.StandardId,
			exam.ExamSubjects.Select(subject => subject.SubjectId).ToList());

		var incompleteSubjectIds = new List<Guid>();
		var divisionIds = exam.ExamDivisions.Select(x => x.DivisionId).ToList();
		var validateCalendarDate = CreateExamCalendarValidator(exam.StandardId, divisionIds, exam.ExamSubjects.Select(subject => subject.ExamDate));

		foreach (var subject in exam.ExamSubjects.Where(subject => !electiveGroupBySubjectId.ContainsKey(subject.SubjectId)))
		{
			if (!HasCompleteScheduleFields(subject))
			{
				incompleteSubjectIds.Add(subject.SubjectId);
				continue;
			}

			ValidateSubjectScheduleValues(subject.SubjectId, subject.ExamDate, subject.StartTime, subject.EndTime, subject.TotalMarks, subject.PassingMarks);
			await validateCalendarDate(subject.ExamDate!.Value);
		}

		var electiveGroups = exam.ExamSubjects
			.Where(subject => electiveGroupBySubjectId.ContainsKey(subject.SubjectId))
			.GroupBy(subject => electiveGroupBySubjectId[subject.SubjectId]);

		foreach (var electiveGroup in electiveGroups)
		{
			var scheduledSubjects = electiveGroup
				.Where(subject => subject.ExamDate.HasValue || subject.StartTime.HasValue || subject.EndTime.HasValue)
				.ToList();

			if (scheduledSubjects.Count == 0)
			{
				throw new BusinessException("ShikshaMitra.Exam:ScheduleIncomplete")
					.WithData("ElectiveGroupId", electiveGroup.Key);
			}

			foreach (var subject in scheduledSubjects)
			{
				if (!HasCompleteScheduleFields(subject))
				{
					incompleteSubjectIds.Add(subject.SubjectId);
					continue;
				}

				ValidateSubjectScheduleValues(subject.SubjectId, subject.ExamDate, subject.StartTime, subject.EndTime, subject.TotalMarks, subject.PassingMarks);
				await validateCalendarDate(subject.ExamDate!.Value);
			}
		}

		if (incompleteSubjectIds.Count > 0)
		{
			throw new BusinessException("ShikshaMitra.Exam:ScheduleIncomplete")
				.WithData("IncompleteSubjectCount", incompleteSubjectIds.Count)
				.WithData("IncompleteSubjectIds", string.Join(", ", incompleteSubjectIds));
		}

		if (exam.ExamSubjects.Any(subject => subject.RoomAssignments.Count > 0))
		{
			await ValidateRoomAssignmentsAsync(exam, exam.ExamSubjects.Select(subject => new ExamRoomSubjectDto
			{
				SubjectId = subject.SubjectId,
				Divisions = subject.RoomAssignments.Select(assignment => new ExamRoomDivisionDto
				{
					DivisionId = assignment.DivisionId,
					RoomIds = assignment.RoomIds
				}).ToList()
			}).ToList());
		}
	}

	private static bool HasCompleteScheduleFields(ExamSubject subject)
	{
		return subject.ExamDate.HasValue
			&& subject.StartTime.HasValue
			&& subject.EndTime.HasValue
			&& subject.TotalMarks.HasValue
			&& subject.PassingMarks.HasValue
			&& subject.GradeScalingId.HasValue;
	}

	private async Task EnsureExamReadyToCompleteAsync(Exam exam)
	{
		var finalEndAt = GetExamFinalEndAt(exam);
		if (!finalEndAt.HasValue)
		{
			throw new BusinessException("ShikshaMitra.Exam:ScheduleIncomplete")
				.WithData("ExamId", exam.Id);
		}

		var schoolTime = await GetExamSchoolTimeAsync();
		if (schoolTime <= finalEndAt.Value)
		{
			throw new BusinessException("ShikshaMitra.Exam:CompletionBeforeScheduleEnd")
				.WithData("ExamId", exam.Id)
				.WithData("FinalSubjectEndAt", finalEndAt.Value.ToString("yyyy-MM-dd HH:mm"))
				.WithData("CurrentAt", schoolTime.ToString("yyyy-MM-dd HH:mm"));
		}

		var divisionIds = exam.ExamDivisions.Select(x => x.DivisionId).ToList();
		foreach (var subject in exam.ExamSubjects)
		{
			foreach (var divisionId in divisionIds)
			{
				var state = (await examMarksWorkflowStateRepository.GetListAsync(w =>
					w.ExamId == exam.Id &&
					w.SubjectId == subject.SubjectId &&
					w.DivisionId == divisionId))
					.FirstOrDefault();

				if (state?.Status != ExamMarksWorkflowStatus.Published)
				{
					throw new BusinessException("ShikshaMitra.Exam:MarksNotPublished")
						.WithData("SubjectId", subject.SubjectId)
						.WithData("DivisionId", divisionId);
				}
			}
		}

		foreach (var divisionId in divisionIds)
		{
			var resultHeader = await resultHeaderRepository.FirstOrDefaultAsync(header =>
				header.ExamId == exam.Id &&
				header.DivisionId == divisionId);

			if (resultHeader?.Status is not (ExamResultStatus.Published or ExamResultStatus.Frozen))
			{
				throw new BusinessException("ShikshaMitra.Exam:ResultNotPublished")
					.WithData("DivisionId", divisionId);
			}
		}
	}

	private static ExamStatus GetEffectiveScheduleStatus(Exam exam, DateTime utcNow)
	{
		var start = GetExamStartDateTime(exam);
		var end = GetExamFinalEndAt(exam);

		// Exam schedule fields contain institution-local wall-clock values. Resolve
		// them against an explicit UTC clock so an Azure/UTC host cannot lag IST by
		// 5.5 hours and leave an active exam in the Published tab.
		return ExamScheduleStatusResolver.Resolve(exam.Status, start, end, utcNow);
	}

	private static DateTime? GetExamStartDateTime(Exam exam)
	{
		return ExamScheduleStatusResolver.GetWindow(exam.ExamSubjects.Select(subject =>
			(subject.ExamDate, subject.StartTime, subject.EndTime))).StartAt;
	}

	private static bool HasExamScheduleEnded(Exam exam, DateTime currentAt)
	{
		var finalEndAt = GetExamFinalEndAt(exam);
		return finalEndAt.HasValue && currentAt > finalEndAt.Value;
	}

	private static DateTime? GetExamStartDate(Exam exam)
	{
		var dates = exam.ExamSubjects
			.Where(subject => subject.ExamDate.HasValue)
			.Select(subject => subject.ExamDate!.Value.Date)
			.ToList();

		return dates.Count == 0 ? null : dates.Min();
	}

	private static ExamScheduleWindow GetExamScheduleWindow(IEnumerable<ExamListSubjectSchedule> subjects)
	{
		return ExamScheduleStatusResolver.GetWindow(subjects.Select(subject =>
			(subject.ExamDate, subject.StartTime, subject.EndTime)));
	}

	private static bool IsExamInDateRange(
		ExamStatus status,
		ExamScheduleWindow window,
		DateTime filterStartDate,
		DateTime filterEndDate,
		bool includeUndatedExams)
	{
		if (!window.FirstDate.HasValue)
		{
			// Pending exams are planning records until step 2 supplies subject
			// dates. Keep them visible in the planning list even when the UI sends
			// the current-week date range explicitly.
			return includeUndatedExams || status == ExamStatus.Pending;
		}

		// Inclusive overlap: an exam that starts or ends on a filter boundary
		// is applicable to that date range.
		return window.FirstDate.Value <= filterEndDate && window.EndAt!.Value >= filterStartDate;
	}

	private sealed record ExamListCandidate(Guid Id, Guid StandardId, Guid StageId, Guid MediumId,
		ExamStatus Status, List<Guid> DivisionIds, List<ExamListSubjectSchedule> Subjects);
	private sealed record ExamListSubjectSchedule(Guid SubjectId, DateTime? ExamDate, DateTime? StartTime, DateTime? EndTime);
	private sealed record ExamListBoundaryCandidate(Guid Id, ExamStatus Status, List<ExamListSubjectSchedule> Subjects);

	private static DateTime? GetExamFinalEndAt(Exam exam)
	{
		return ExamScheduleStatusResolver.GetWindow(exam.ExamSubjects.Select(subject =>
			(subject.ExamDate, subject.StartTime, subject.EndTime))).EndAt;
	}

	private static bool HasCompleteSchedule(ExamSubject subject)
	{
		var hasRequiredTime = subject.ExamDate.HasValue &&
			subject.StartTime.HasValue &&
			subject.EndTime.HasValue;
		var hasRequiredMarks = subject.TotalMarks.HasValue && subject.PassingMarks.HasValue;
		var hasRequiredGradeScale = subject.GradeScalingId.HasValue;

		return hasRequiredTime && hasRequiredMarks && hasRequiredGradeScale;
	}

	private static void EnsureRequiredScheduleFieldsPresent(ExamSubject subject)
	{
		if (!subject.TotalMarks.HasValue || !subject.PassingMarks.HasValue)
		{
			throw new BusinessException("ShikshaMitra.Exam:ScheduleIncomplete")
				.WithData("SubjectId", subject.SubjectId);
		}

		if (!subject.GradeScalingId.HasValue)
		{
			throw new BusinessException("ShikshaMitra.Exam:ScheduleIncomplete")
				.WithData("SubjectId", subject.SubjectId);
		}
	}

	private static bool IsExamScheduleComplete(
		Exam exam,
		IReadOnlyDictionary<(Guid StandardId, Guid SubjectId), Guid> electiveGroupByStandardAndSubject)
	{
		if (exam.ExamSubjects.Count == 0)
		{
			return false;
		}

		var coreSubjects = exam.ExamSubjects
			.Where(subject => !electiveGroupByStandardAndSubject.ContainsKey((exam.StandardId, subject.SubjectId)))
			.ToList();

		if (coreSubjects.Any(subject => !HasCompleteSchedule(subject)))
		{
			return false;
		}

		var electiveGroups = exam.ExamSubjects
			.Where(subject => electiveGroupByStandardAndSubject.ContainsKey((exam.StandardId, subject.SubjectId)))
			.GroupBy(subject => electiveGroupByStandardAndSubject[(exam.StandardId, subject.SubjectId)]);

		return electiveGroups.All(group => group.Any(HasCompleteSchedule));
	}

	private static List<ExamSubject> GetRoomRequiredSubjects(
		Exam exam,
		IReadOnlyDictionary<(Guid StandardId, Guid SubjectId), Guid> electiveGroupByStandardAndSubject)
	{
		return exam.ExamSubjects
			.Where(subject =>
				!electiveGroupByStandardAndSubject.ContainsKey((exam.StandardId, subject.SubjectId)) ||
				HasCompleteSchedule(subject))
			.ToList();
	}

	private async Task<Dictionary<Guid, Guid>> GetElectiveGroupIdsBySubjectAsync(Guid standardId, IReadOnlyCollection<Guid> subjectIds)
	{
		var standardMap = await GetElectiveGroupIdsByStandardAndSubjectAsync([standardId], subjectIds);
		return standardMap
			.Where(item => item.Key.StandardId == standardId)
			.ToDictionary(item => item.Key.SubjectId, item => item.Value);
	}

	private async Task<Dictionary<(Guid StandardId, Guid SubjectId), Guid>> GetElectiveGroupIdsByStandardAndSubjectAsync(
		IReadOnlyCollection<Guid> standardIds,
		IReadOnlyCollection<Guid> subjectIds)
	{
		var validStandardIds = standardIds.Where(id => id != Guid.Empty).Distinct().ToList();
		var validSubjectIds = subjectIds.Where(id => id != Guid.Empty).Distinct().ToList();
		if (validStandardIds.Count == 0 || validSubjectIds.Count == 0)
		{
			return [];
		}

		var assignments = await AsyncExecuter.ToListAsync((await assignmentRepository.GetQueryableAsync())
			.Where(a => validStandardIds.Contains(a.StandardId) &&
				validSubjectIds.Contains(a.SubjectId) && a.ElectiveGroupId.HasValue)
			.Select(a => new { a.StandardId, a.SubjectId, a.ElectiveGroupId }));

		return assignments
			.GroupBy(a => (a.StandardId, a.SubjectId))
			.ToDictionary(group => group.Key, group => group.First().ElectiveGroupId!.Value);
	}
}
