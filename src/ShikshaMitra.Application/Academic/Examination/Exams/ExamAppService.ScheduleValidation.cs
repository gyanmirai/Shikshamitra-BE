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
	private static List<NormalizedExamSubjectSchedule> NormalizeScheduleRows(IEnumerable<ExamSubjectScheduleDto> rows)
	{
		return rows.Select(row =>
		{
			var examDate = row.ExamDate?.Date;
			return new NormalizedExamSubjectSchedule(
				row.SubjectId,
				row.ElectiveGroupId,
				row.Notes,
				examDate,
				CombineExamDateAndTime(examDate, row.StartTime),
				CombineExamDateAndTime(examDate, row.EndTime),
				row.TotalMarks,
				row.PassingMarks,
				row.GradeScalingId);
		}).ToList();
	}

	private static DateTime? CombineExamDateAndTime(DateTime? examDate, DateTimeOffset? time)
	{
		if (!examDate.HasValue || !time.HasValue)
		{
			return null;
		}

		return examDate.Value.Date.Add(time.Value.TimeOfDay);
	}

	private async Task ValidateScheduleInputAsync(Exam exam, List<NormalizedExamSubjectSchedule> rows)
	{
		var examSubjectIds = exam.ExamSubjects.Select(x => x.SubjectId).ToHashSet();
		rows = rows
			.Where(x => x.SubjectId != Guid.Empty || x.ElectiveGroupId.HasValue)
			.ToList();

		if (rows.Count == 0)
		{
			throw new BusinessException("ShikshaMitra.Exam:ScheduleSubjectRequired");
		}

		var emptyElectiveGroup = rows
			.Where(row => row.ElectiveGroupId.HasValue)
			.GroupBy(row => row.ElectiveGroupId!.Value)
			.FirstOrDefault(group => group.All(row =>
				!row.ExamDate.HasValue ||
				!row.StartTime.HasValue ||
				!row.EndTime.HasValue));

		if (emptyElectiveGroup != null)
		{
			throw new BusinessException("ShikshaMitra.Exam:ScheduleSubjectRequired")
				.WithData("ElectiveGroupId", emptyElectiveGroup.Key);
		}

		var validateCalendarDate = CreateExamCalendarValidator(exam.StandardId, exam.ExamDivisions.Select(division => division.DivisionId), rows.Select(row => row.ExamDate));
		foreach (var row in rows)
		{
			var subjectId = row.ElectiveGroupId ?? row.SubjectId;
			if (!examSubjectIds.Contains(subjectId) && !examSubjectIds.Contains(row.SubjectId))
			{
				throw new BusinessException("ShikshaMitra.Exam:SubjectNotInExam")
					.WithData("SubjectId", subjectId);
			}

			ValidateSubjectScheduleValues(subjectId, row.ExamDate, row.StartTime, row.EndTime, row.TotalMarks, row.PassingMarks);
			if (row.ExamDate.HasValue)
			{
				await validateCalendarDate(row.ExamDate.Value);
			}
		}

		EnsureNoIncomingScheduleOverlap(rows);
	}

	private static void ValidateSubjectScheduleValues(
		Guid subjectId,
		DateTime? examDate,
		DateTime? startTime,
		DateTime? endTime,
		double? totalMarks,
		double? passingMarks)
	{
		var hasAnyTime = examDate.HasValue || startTime.HasValue || endTime.HasValue;
		if (hasAnyTime && (!examDate.HasValue || !startTime.HasValue || !endTime.HasValue))
		{
			throw new BusinessException("ShikshaMitra.Exam:ScheduleTimeIncomplete")
				.WithData("SubjectId", subjectId);
		}

		if (startTime.HasValue && endTime.HasValue && startTime.Value >= endTime.Value)
		{
			throw new BusinessException("ShikshaMitra.Exam:InvalidScheduleTime")
				.WithData("SubjectId", subjectId);
		}

		if (totalMarks.HasValue && totalMarks.Value <= 0)
		{
			throw new BusinessException("ShikshaMitra.Exam:InvalidTotalMarks")
				.WithData("SubjectId", subjectId);
		}

		if (passingMarks.HasValue && (passingMarks.Value < 0 || (totalMarks.HasValue && passingMarks.Value > totalMarks.Value)))
		{
			throw new BusinessException("ShikshaMitra.Exam:InvalidPassingMarks")
				.WithData("SubjectId", subjectId);
		}
	}

	private static void EnsureNoIncomingScheduleOverlap(List<NormalizedExamSubjectSchedule> rows)
	{
		var scheduled = rows
			.Where(x => x.ExamDate.HasValue && x.StartTime.HasValue && x.EndTime.HasValue)
			.Select(x => new
			{
				x.SubjectId,
				x.ElectiveGroupId,
				Date = x.ExamDate!.Value.Date,
				Start = x.StartTime!.Value,
				End = x.EndTime!.Value
			})
			.ToList();

		for (var i = 0; i < scheduled.Count; i++)
		{
			for (var j = i + 1; j < scheduled.Count; j++)
			{
				var left = scheduled[i];
				var right = scheduled[j];
				if (left.Date == right.Date && left.Start < right.End && left.End > right.Start)
				{
					if (IsSameElectiveGroup(left.ElectiveGroupId, right.ElectiveGroupId))
					{
						continue;
					}

					throw new BusinessException("ShikshaMitra.Exam:ScheduleOverlap")
						.WithData("SubjectId", right.SubjectId)
						.WithData("ExamDate", left.Date.ToString("yyyy-MM-dd"));
				}
			}
		}
	}

	private static bool IsSameElectiveGroup(Guid? leftElectiveGroupId, Guid? rightElectiveGroupId)
	{
		return leftElectiveGroupId.HasValue &&
			rightElectiveGroupId.HasValue &&
			leftElectiveGroupId.Value == rightElectiveGroupId.Value;
	}

	private async Task SyncScheduleToAcademicCalendarAsync(Exam exam, IReadOnlyCollection<NormalizedExamSubjectSchedule> subjectSchedules)
	{
		var academicMediumId = await GetAcademicMediumIdForStandardAsync(exam.StandardId);
		var scheduledRows = subjectSchedules
			.Where(row => row.ExamDate.HasValue)
			.Select(row => (
				SubjectId: row.ElectiveGroupId ?? row.SubjectId,
				Date: row.ExamDate!.Value.Date,
				row.StartTime,
				row.EndTime
			))
			.GroupBy(row => new { row.SubjectId, row.Date, row.StartTime, row.EndTime })
			.Select(group => group.First())
			.ToList();

		if (scheduledRows.Count == 0)
		{
			return;
		}

		var minDate = scheduledRows.Min(row => row.Date);
		var maxDate = scheduledRows.Max(row => row.Date);
		var calendars = await calendarRepository.GetListAsync(calendar =>
			calendar.AcademicMediumId == academicMediumId &&
			calendar.Status != CalendarStatus.Archived &&
			calendar.StartDate.Date <= maxDate &&
			calendar.EndDate.Date >= minDate);

		if (calendars.Count == 0)
		{
			throw new BusinessException("ShikshaMitra.Exam:AcademicCalendarNotFound")
				.WithData("StartDate", minDate.ToString("yyyy-MM-dd"))
				.WithData("EndDate", maxDate.ToString("yyyy-MM-dd"));
		}

		var syncMarker = $"{AcademicCalendarConsts.ExamSyncDescriptionPrefix}{exam.Id}";
		var existingSyncedDays = await calendarDayRepository.GetListAsync(day =>
			day.DayType == DayType.Exam &&
			day.Status == CalendarDayStatus.Active &&
			day.Description != null &&
			day.Description.Contains(syncMarker));

		foreach (var day in existingSyncedDays)
		{
			day.Cancel("Refreshed from examination schedule.");
			await calendarDayRepository.UpdateAsync(day);
		}

		var subjectNames = await ResolveExamScheduleSubjectNamesAsync(scheduledRows.Select(row => row.SubjectId).Distinct().ToList());

		foreach (var row in scheduledRows)
		{
			var calendar = SelectExamCalendar(calendars, row.Date);

			if (calendar == null)
			{
				throw new BusinessException("ShikshaMitra.Exam:AcademicCalendarNotFound")
					.WithData("ExamDate", row.Date.ToString("yyyy-MM-dd"));
			}

			var subjectName = subjectNames.GetValueOrDefault(row.SubjectId, "Subject");
			var calendarDay = new AcademicCalendarDay(
				GuidGenerator.Create(),
				CurrentTenant.Id,
				calendar.Id,
				row.Date,
				DayType.Exam,
				$"{exam.ExamName} ({subjectName})",
				syncMarker,
				appliesToAll: false,
				standardId: exam.StandardId,
				divisionId: null,
				holidayCategory: null,
				startTime: row.StartTime?.TimeOfDay,
				endTime: row.EndTime?.TimeOfDay,
				examTypeId: exam.ExamTypeId,
				linkedExamId: exam.Id,
				examStartTime: row.StartTime?.TimeOfDay,
				examEndTime: row.EndTime?.TimeOfDay);

			await calendarDayRepository.InsertAsync(calendarDay);
		}
	}

	private async Task<Dictionary<Guid, string>> ResolveExamScheduleSubjectNamesAsync(List<Guid> subjectIds)
	{
		var subjectNames = new Dictionary<Guid, string>();
		if (subjectIds.Count == 0)
		{
			return subjectNames;
		}

		var subjects = await subjectRepository.GetListAsync(subject => subjectIds.Contains(subject.Id));
		foreach (var subject in subjects)
		{
			subjectNames[subject.Id] = string.IsNullOrWhiteSpace(subject.DisplayName)
				? subject.Name
				: subject.DisplayName!;
		}

		var unresolvedIds = subjectIds.Where(id => !subjectNames.ContainsKey(id)).ToList();
		if (unresolvedIds.Count == 0)
		{
			return subjectNames;
		}

		var electiveGroups = await electiveGroupRepository.GetListAsync(group => unresolvedIds.Contains(group.Id));
		foreach (var group in electiveGroups)
		{
			subjectNames[group.Id] = group.Name;
		}

		return subjectNames;
	}
}
