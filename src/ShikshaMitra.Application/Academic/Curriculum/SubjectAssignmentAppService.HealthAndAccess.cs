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
	private async Task SynchronizeWeeklyPeriodsAndRecalculateHealthAsync(List<AssignedSubject> assignments, Guid classId)
	{
		var weeklySlot = await weeklyLectureSlotRepository.FindByStandardIdAsync(classId);
		var weeklyLecturesBySubject = weeklySlot?.Subjects
			.Where(s => s.SubjectId.HasValue)
			.ToDictionary(s => s.SubjectId!.Value, s => s.WeeklyLectures)
			?? new Dictionary<Guid, int>();
		var weeklyLecturesByElective = weeklySlot?.Subjects
			.Where(s => s.ElectiveGroupId.HasValue)
			.ToDictionary(s => s.ElectiveGroupId!.Value, s => s.WeeklyLectures)
			?? new Dictionary<Guid, int>();

		foreach (var a in assignments)
		{
			var lectures = 0;
			if (a.SubjectType == SubjectType.Elective && a.ElectiveGroupId.HasValue)
			{
				lectures = weeklyLecturesByElective.GetValueOrDefault(a.ElectiveGroupId.Value, 0);
			}
			else
			{
				lectures = weeklyLecturesBySubject.GetValueOrDefault(a.SubjectId, 0);
			}

			if (a.WeeklyPeriods != lectures)
			{
				a.WeeklyPeriods = lectures;
			}
			a.RecalculateSetupHealth();
			await assignmentRepository.UpdateAsync(a);
		}
	}

	private async Task<Dictionary<Guid, SubjectAssignmentReadMetrics>> BuildSubjectAssignmentReadMetricsAsync(
		IReadOnlyCollection<AssignedSubject> assignments,
		Guid classId)
	{
		if (assignments.Count == 0)
		{
			return new Dictionary<Guid, SubjectAssignmentReadMetrics>();
		}

		return BuildSubjectAssignmentReadMetrics(assignments, await weeklyLectureSlotRepository.FindByStandardIdAsync(classId));
	}

	private static Dictionary<Guid, SubjectAssignmentReadMetrics> BuildSubjectAssignmentReadMetrics(
		IReadOnlyCollection<AssignedSubject> assignments, WeeklyLectureSlot? weeklySlot,
		IReadOnlyDictionary<Guid, int>? chapterCounts = null)
	{
		var weeklyLecturesBySubject = weeklySlot?.Subjects
			.Where(s => s.SubjectId.HasValue)
			.ToDictionary(s => s.SubjectId!.Value, s => s.WeeklyLectures)
			?? new Dictionary<Guid, int>();
		var weeklyLecturesByElective = weeklySlot?.Subjects
			.Where(s => s.ElectiveGroupId.HasValue)
			.ToDictionary(s => s.ElectiveGroupId!.Value, s => s.WeeklyLectures)
			?? new Dictionary<Guid, int>();

		return assignments.ToDictionary(
			a => a.Id,
			a =>
			{
				var weeklyPeriods = a.SubjectType == SubjectType.Elective && a.ElectiveGroupId.HasValue
					? weeklyLecturesByElective.GetValueOrDefault(a.ElectiveGroupId.Value, 0)
					: weeklyLecturesBySubject.GetValueOrDefault(a.SubjectId, 0);

				return new SubjectAssignmentReadMetrics(
					weeklyPeriods,
					CalculateSetupHealthScore(a, weeklyPeriods, chapterCounts?.GetValueOrDefault(a.Id)));
			});
	}

	private static SubjectAssignmentReadMetrics GetReadMetrics(
		IReadOnlyDictionary<Guid, SubjectAssignmentReadMetrics> metrics,
		AssignedSubject assignment)
	{
		return metrics.TryGetValue(assignment.Id, out var value)
			? value
			: SubjectAssignmentReadMetrics.FromAssignment(assignment);
	}

	private static int CalculateSetupHealthScore(AssignedSubject assignment, int weeklyPeriods, int? chapterCount = null)
	{
		var score = 0;
		if (!string.IsNullOrWhiteSpace(assignment.SubjectCode)) score += 10;
		score += 10;
		if (assignment.Teachers.Any(t => t.TeacherType == SubjectTeacherType.Primary)) score += 20;
		if (HasMeaningfulContent(assignment.LearningGoals)) score += 15;
		if (HasMeaningfulContent(assignment.Description)) score += 5;
		if (HasMeaningfulContent(assignment.Prerequisites)) score += 5;
		if ((chapterCount ?? assignment.Chapters.Count) > 0) score += 15;
		if ((chapterCount ?? assignment.Chapters.Count) >= 3) score += 10;
		if (weeklyPeriods > 0) score += 5;
		if (assignment.Documents.Count > 0) score += 5;

		return Math.Min(score, 100);
	}

	private static bool HasMeaningfulContent(string? value)
	{
		if (string.IsNullOrWhiteSpace(value))
		{
			return false;
		}

		var text = System.Text.RegularExpressions.Regex.Replace(value, "<.*?>", string.Empty);
		text = text.Replace("&nbsp;", " ").Trim();
		return !string.IsNullOrWhiteSpace(text);
	}

	private async Task<IQueryable<AssignedSubject>> ApplyCurrentUserAssignmentScopeAsync(
		IQueryable<AssignedSubject> query)
	{
		return await assignmentScope.FilterAsync(query);
	}

	internal async Task EnsureCurrentUserCanAccessAssignmentAsync(
		AssignedSubject assignment,
		string operation, Guid? academicMediumId = null)
	{
		await assignmentScope.ValidateContextAsync(assignment, academicMediumId);
		var hasTenantWideScope = await userScopeAccessService.CurrentUserHasTenantWideScopeAsync();

		// Subject-teacher ownership remains valid even when the same employee also owns a
		// class. The list query combines these access paths, so detail reads must use the
		// same additive rule instead of treating class-teacher access as an exclusive mode.
		if (!hasTenantWideScope && operation == "subject-assignment-read")
		{
			var currentEmployeeId = await GetCurrentEmployeeIdAsync();
			if (currentEmployeeId.HasValue && await IsTeacherAssignedToSubjectAsync(assignment, currentEmployeeId.Value))
			{
				return;
			}

			if (CurrentUser.Id.HasValue)
			{
				var reporteeEmployeeIds = await reportingManagerAccessService.GetReporteeEmployeeIdsAsync(CurrentUser.Id.Value);
				foreach (var reporteeEmployeeId in reporteeEmployeeIds)
				{
					if (await IsTeacherAssignedToSubjectAsync(assignment, reporteeEmployeeId))
					{
						return;
					}
				}
			}
		}

		await assignmentScope.EnsureAsync(assignment);
	}

	private Task<bool> HasClassTeacherAccessAsync() =>
		CurrentUser.Id.HasValue
			? classTeacherAccessService.HasAssignmentAsync(CurrentUser.Id.Value)
			: Task.FromResult(false);

	private async Task<Guid?> GetCurrentEmployeeIdAsync()
	{
		if (!CurrentUser.Id.HasValue)
		{
			return null;
		}

		var employee = await employeeRepository.FirstOrDefaultAsync(
			candidate => candidate.UserId == CurrentUser.Id.Value);
		return employee?.Id;
	}

	private async Task<bool> IsTeacherAssignedToSubjectAsync(
		AssignedSubject assignment,
		Guid employeeId)
	{
		if (assignment.Teachers.Any(teacher => teacher.TeacherId == employeeId))
		{
			return true;
		}

		return await teacherSubjectAllocationRepository.AnyAsync(allocation =>
			allocation.StandardId == assignment.StandardId &&
			allocation.SubjectId == assignment.SubjectId &&
			allocation.Teachers.Any(teacher => teacher.TeacherId == employeeId));
	}

	private sealed record SubjectAssignmentReadMetrics(int WeeklyPeriods, int SetupHealthScore)
	{
		public static SubjectAssignmentReadMetrics FromAssignment(AssignedSubject assignment)
		{
			return new SubjectAssignmentReadMetrics(assignment.WeeklyPeriods, assignment.SetupHealthScore);
		}
	}
}
