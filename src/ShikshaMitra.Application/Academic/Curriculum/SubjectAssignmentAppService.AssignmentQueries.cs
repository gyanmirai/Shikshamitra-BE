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
	public async Task<SubjectAssignmentPagedResponse> GetListAsync(
		Guid classId,
		int page,
		int pageSize,
		SubjectStatus? status = null,
		bool includeArchived = false,
		string? teacherSearch = null,
		Guid? divisionId = null
	)
	{
		var query = await assignmentScope.TenantAssignmentsAsync(await assignmentRepository.GetQueryableAsync());
		var scopedAssignmentIds = (await assignmentScope.FilterAsync(query.Where(assignment => assignment.StandardId == classId))).Select(assignment => assignment.Id);
		var hasTenantWideScope = await userScopeAccessService.CurrentUserHasTenantWideScopeAsync();
		var hasClassTeacherAccess = await HasClassTeacherAccessAsync();
		var reportingEmployeeIds = CurrentUser.Id.HasValue
			? await reportingManagerAccessService.GetReporteeEmployeeIdsAsync(CurrentUser.Id.Value)
			: [];
		Guid? currentEmployeeId = null;

		// AssignedSubjectTeacher.TeacherId is an HR Employee ID, not an identity User ID.
		// A subject teacher may read their own assignments even when they have no broader
		// class/division scope; all other records still use the normal scope filter.
		if (!hasTenantWideScope)
		{
			currentEmployeeId = await GetCurrentEmployeeIdAsync();
			var eligibleTeacherIds = reportingEmployeeIds.ToHashSet();
			if (currentEmployeeId.HasValue)
			{
				eligibleTeacherIds.Add(currentEmployeeId.Value);
			}
			var allocatedSubjectIds = new List<Guid>();
			if (eligibleTeacherIds.Count > 0)
			{
				// Teacher Assignment stores the effective class/division/subject allocation
				// separately from the optional teacher list on AssignedSubject. Both sources
				// must grant read access to the assigned subject.
				var allocationQuery = await teacherSubjectAllocationRepository.GetQueryableAsync();
				allocatedSubjectIds = await AsyncExecuter.ToListAsync(
					allocationQuery
						.Where(allocation =>
							allocation.StandardId == classId &&
							(!divisionId.HasValue || allocation.DivisionId == divisionId.Value) &&
							allocation.Teachers.Any(teacher =>
								Enumerable.Contains(eligibleTeacherIds, teacher.TeacherId)))
						.Select(allocation => allocation.SubjectId)
						.Distinct());
			}

			if (!hasClassTeacherAccess)
			{
				query = query.Where(assignment =>
					scopedAssignmentIds.Contains(assignment.Id) || assignment.Teachers.Any(teacher =>
						Enumerable.Contains(eligibleTeacherIds, teacher.TeacherId)) ||
					Enumerable.Contains(allocatedSubjectIds, assignment.SubjectId));
			}
			else
			{
				// A teacher can simultaneously own a class and teach a subject in another
				// class. Class-teacher access and subject-teacher access are additive; a
				// class-teacher assignment must not hide explicitly allocated subjects.
				var classTeacherQuery = await ApplyCurrentUserAssignmentScopeAsync(query);
				var classTeacherAssignmentIds = await AsyncExecuter.ToListAsync(
					classTeacherQuery.Select(assignment => assignment.Id));

				query = query.Where(assignment =>
					Enumerable.Contains(classTeacherAssignmentIds, assignment.Id) ||
					assignment.Teachers.Any(teacher =>
						Enumerable.Contains(eligibleTeacherIds, teacher.TeacherId)) ||
					Enumerable.Contains(allocatedSubjectIds, assignment.SubjectId));
			}
		}
		else
		{
			query = await ApplyCurrentUserAssignmentScopeAsync(query);
		}

		query = query.Where(a => a.StandardId == classId);
		if (status.HasValue)
		{
			query = query.Where(a => a.Status == status.Value);
		}
		else if (!includeArchived)
		{
			query = query.Where(a => a.Status == SubjectStatus.Published);
		}

		var groupKeys = await GetAssignmentListGroupKeysAsync(query, teacherSearch);
		var totalCount = groupKeys.Count;
		var totalPages = (int) Math.Ceiling(totalCount / (double) pageSize);
		var selectedIds = groupKeys.Skip(page * pageSize).Take(pageSize).SelectMany(ids => ids).ToList();
		if (selectedIds.Count == 0)
		{
			return new SubjectAssignmentPagedResponse
			{
				TotalCount = totalCount,
				CurrentPage = page,
				PageSize = pageSize,
				TotalPages = totalPages,
				Items = []
			};
		}

		var pageQuery = query.Where(assignment => selectedIds.Contains(assignment.Id));
		var chapterCounts = (await AsyncExecuter.ToListAsync(pageQuery.Select(assignment => new
		{
			assignment.Id,
			Count = assignment.Chapters.Count()
		}))).ToDictionary(assignment => assignment.Id, assignment => assignment.Count);
		var assignmentQuery = await assignmentRepository.WithDetailsAsync(a => a.Teachers);
		var pageAssignmentIds = pageQuery.Select(assignment => assignment.Id);
		var assignments = await AsyncExecuter.ToListAsync(assignmentQuery
			.Where(assignment => pageAssignmentIds.Contains(assignment.Id)).OrderBy(assignment => assignment.Id));
		var weeklySlot = await weeklyLectureSlotRepository.FindByStandardIdAsync(classId);
		var readMetrics = BuildSubjectAssignmentReadMetrics(assignments, weeklySlot, chapterCounts);

		// Group assignments
		var groupedAssignments = new List<SubjectAssignmentGroupDto>();

		var groupedByElective = assignments
			.Where(a => a.SubjectType == SubjectType.Elective && a.ElectiveGroupId.HasValue)
			.GroupBy(a => a.ElectiveGroupId)
			.ToList();

		var coreSubjects = assignments
			.Where(a => a.SubjectType == SubjectType.Core || (a.SubjectType == SubjectType.Elective && !a.ElectiveGroupId.HasValue))
			.ToList();



		// I need to fetch all subjects for these assignments to get Name and Color.
		var subjectIds = assignments.Select(x => x.SubjectId).Distinct().ToList();
		var subjectsDict = (await subjectRepository.GetListAsync(s => subjectIds.Contains(s.Id)))
						   .ToDictionary(s => s.Id);

		var electiveGroupIds = assignments.Where(x => x.ElectiveGroupId.HasValue).Select(x => x.ElectiveGroupId!.Value).Distinct().ToList();
		var electiveGroupsDict = (await electiveGroupRepository.GetListAsync(g => electiveGroupIds.Contains(g.Id)))
								 .ToDictionary(g => g.Id);

		// Fetch weekly lecture slot for this class to compute total/occupied/unoccupied slots
		// subjectId -> allocated weekly lectures
		var weeklyLecturesBySubject = weeklySlot?.Subjects
			.Where(s => s.SubjectId.HasValue)
			.ToDictionary(s => s.SubjectId!.Value, s => s.WeeklyLectures)
			?? new Dictionary<Guid, int>();
		var weeklyLecturesByElective = weeklySlot?.Subjects
			.Where(s => s.ElectiveGroupId.HasValue)
			.ToDictionary(s => s.ElectiveGroupId!.Value, s => s.WeeklyLectures)
			?? new Dictionary<Guid, int>();

		var timetableQuery = (await timetableRepository.GetQueryableAsync()).Where(timetable => timetable.StandardId == classId);
		var occupiedBySubject = (await AsyncExecuter.ToListAsync(timetableQuery
			.SelectMany(timetable => timetable.Slots).SelectMany(slot => slot.Subjects)
			.Where(subject => subjectIds.Contains(subject.SubjectId))
			.GroupBy(subject => subject.SubjectId)
			.Select(group => new { SubjectId = group.Key, Count = group.Count() })))
			.ToDictionary(group => group.SubjectId, group => group.Count);
		var usage = await LoadAssignmentListUsageAsync(classId, subjectIds, electiveGroupIds, occupiedBySubject);

		// Bulk-load every assigned teacher once for the flat teacher list and legacy primary fields.
		var allAssignmentTeacherIds = assignments
			.SelectMany(a => a.Teachers)
			.Select(t => t.TeacherId)
			.Distinct()
			.ToList();
		var (teacherNamesDict, teacherDisplayNamesDict) = await LoadAssignmentListTeacherNamesAsync(allAssignmentTeacherIds);

		foreach (var coreAssignment in coreSubjects)
		{
			subjectsDict.TryGetValue(coreAssignment.SubjectId, out var subject);
			var metrics = GetReadMetrics(readMetrics, coreAssignment);
			var totalSlots = weeklyLecturesBySubject.GetValueOrDefault(coreAssignment.SubjectId, 0);
			var occupiedSlots = occupiedBySubject.GetValueOrDefault(coreAssignment.SubjectId, 0);
			var primaryTeacherEntries = coreAssignment.Teachers
				.Where(t => t.TeacherType == SubjectTeacherType.Primary)
				.ToList();
			var primaryTeacherNames = primaryTeacherEntries
				.Select(t => teacherNamesDict.GetValueOrDefault(t.TeacherId))
				.Where(name => !string.IsNullOrWhiteSpace(name)).Select(name => name!)
				.Distinct(StringComparer.OrdinalIgnoreCase)
				.ToList();
			var primaryTeacherEntry = primaryTeacherEntries.FirstOrDefault();
			var teacherNames = coreAssignment.Teachers
				.Select(teacher => teacherDisplayNamesDict.GetValueOrDefault(teacher.TeacherId)
					?? teacherNamesDict.GetValueOrDefault(teacher.TeacherId))
				.Where(name => !string.IsNullOrWhiteSpace(name)).Select(name => name!)
				.Distinct(StringComparer.OrdinalIgnoreCase)
				.ToList();
			var usageParts = BuildAssignmentUsageParts(usage,
				new[] { coreAssignment.SubjectId },
				coreAssignment.ElectiveGroupId,
				chapterCounts.GetValueOrDefault(coreAssignment.Id));

			groupedAssignments.Add(new SubjectAssignmentGroupDto
			{
				Id = coreAssignment.Id,
				SubjectType = coreAssignment.SubjectType,
				Status = coreAssignment.Status,
				Color = subject?.Color,
				TotalSlots = totalSlots,
				OccupiedSlots = occupiedSlots,
				UnoccupiedSlots = totalSlots - occupiedSlots,
				SetupHealthScore = metrics.SetupHealthScore,
				ChaptersCount = chapterCounts.GetValueOrDefault(coreAssignment.Id),
				WeeklyPeriods = metrics.WeeklyPeriods,
				PrimaryTeacherId = primaryTeacherEntry?.TeacherId.ToString(),
				PrimaryTeacherName = primaryTeacherNames.FirstOrDefault(),
				PrimaryTeacherNames = primaryTeacherNames,
				TeacherNames = teacherNames,
				LastUpdatedAt = coreAssignment.LastModificationTime ?? coreAssignment.CreationTime,
				IsAiSuggested = coreAssignment.IsAiSuggested,
				IsCopiedFromPreviousYear = coreAssignment.IsCopiedFromPreviousYear,
				CanDelete = usageParts.Count == 0,
				DeleteDisabledReason = usageParts.Count == 0
					? null
					: $"This subject is already used in {string.Join(", ", usageParts)}.",
				Subjects = new List<SubjectLiteDto>
				{
					new SubjectLiteDto
					{
						SubjectType = coreAssignment.SubjectType,
						SubjectId = coreAssignment.SubjectId,
						SubjectName = subject?.Name,
						SubjectCode = coreAssignment.SubjectCode,
						Color = subject?.Color
					}
				}
			});
		}

		foreach (var group in groupedByElective)
		{
			var first = group.First();
			electiveGroupsDict.TryGetValue(first.ElectiveGroupId!.Value, out var electiveGroup);
			var groupMetrics = group.Select(a => GetReadMetrics(readMetrics, a)).ToList();
			var electiveTotalSlots = weeklyLecturesByElective.GetValueOrDefault(first.ElectiveGroupId!.Value, 0);
			var electiveOccupiedSlots = group.Sum(a => occupiedBySubject.GetValueOrDefault(a.SubjectId, 0));
			var avgHealth = groupMetrics.Count > 0 ? (int) groupMetrics.Average(a => a.SetupHealthScore) : 0;
			var primaryTeacherEntries = group
				.SelectMany(a => a.Teachers)
				.Where(t => t.TeacherType == SubjectTeacherType.Primary)
				.ToList();
			var primaryTeacherNames = primaryTeacherEntries
				.Select(t => teacherNamesDict.GetValueOrDefault(t.TeacherId))
				.Where(name => !string.IsNullOrWhiteSpace(name)).Select(name => name!)
				.Distinct(StringComparer.OrdinalIgnoreCase)
				.ToList();
			var firstPrimary = primaryTeacherEntries.FirstOrDefault();
			var teacherNames = group
				.SelectMany(assignment => assignment.Teachers)
				.Select(teacher => teacherDisplayNamesDict.GetValueOrDefault(teacher.TeacherId)
					?? teacherNamesDict.GetValueOrDefault(teacher.TeacherId))
				.Where(name => !string.IsNullOrWhiteSpace(name)).Select(name => name!)
				.Distinct(StringComparer.OrdinalIgnoreCase)
				.ToList();
			var subjectIdsInGroup = group.Select(a => a.SubjectId).ToList();
			var usageParts = BuildAssignmentUsageParts(usage,
				subjectIdsInGroup,
				first.ElectiveGroupId,
				group.Sum(a => chapterCounts.GetValueOrDefault(a.Id)));

			groupedAssignments.Add(new SubjectAssignmentGroupDto
			{
				Id = first.Id,
				SubjectType = SubjectType.Elective,
				Status = first.Status,
				ElectiveGroupId = first.ElectiveGroupId,
				ElectiveGroupName = electiveGroup?.Name,
				Color = electiveGroup?.Color,
				TotalSlots = electiveTotalSlots,
				OccupiedSlots = electiveOccupiedSlots,
				UnoccupiedSlots = electiveTotalSlots - electiveOccupiedSlots,
				SetupHealthScore = avgHealth,
				ChaptersCount = group.Sum(a => chapterCounts.GetValueOrDefault(a.Id)),
				WeeklyPeriods = groupMetrics.FirstOrDefault()?.WeeklyPeriods ?? first.WeeklyPeriods,
				PrimaryTeacherId = firstPrimary?.TeacherId.ToString(),
				PrimaryTeacherName = primaryTeacherNames.FirstOrDefault(),
				PrimaryTeacherNames = primaryTeacherNames,
				TeacherNames = teacherNames,
				LastUpdatedAt = first.LastModificationTime ?? first.CreationTime,
				IsAiSuggested = first.IsAiSuggested,
				IsCopiedFromPreviousYear = first.IsCopiedFromPreviousYear,
				CanDelete = usageParts.Count == 0,
				DeleteDisabledReason = usageParts.Count == 0
					? null
					: $"This subject group is already used in {string.Join(", ", usageParts)}.",
				Subjects = group.Select(a =>
				{
					subjectsDict.TryGetValue(a.SubjectId, out var subj);
					return new SubjectLiteDto
					{
						SubjectType = a.SubjectType,
						SubjectId = a.SubjectId,
						SubjectName = subj?.Name,
						SubjectCode = a.SubjectCode,
						Color = subj?.Color
					};
				}).ToList()
			});
		}

		return new SubjectAssignmentPagedResponse
		{
			TotalCount = totalCount,
			CurrentPage = page,
			PageSize = pageSize,
			TotalPages = totalPages,
			Items = groupedAssignments
		};
	}

	public async Task<SubjectAssignmentDto> GetAsync(Guid assignmentId)
	{
		var baseQuery = await assignmentRepository.WithDetailsAsync(a => a.Teachers, a => a.Documents, a => a.Subject, a => a.Chapters);

		var assignment = await AsyncExecuter.FirstOrDefaultAsync(
			baseQuery.Where(a => a.Id == assignmentId)
		) ?? throw new Volo.Abp.Domain.Entities.EntityNotFoundException(typeof(AssignedSubject), assignmentId);
		await EnsureCurrentUserCanAccessAssignmentAsync(assignment, operation: "subject-assignment-read");

		List<AssignedSubject> groupAssignments;
		if (assignment.ElectiveGroupId.HasValue)
		{
			groupAssignments = await AsyncExecuter.ToListAsync(
				baseQuery.Where(a => a.ElectiveGroupId == assignment.ElectiveGroupId && a.StandardId == assignment.StandardId)
			);
		}
		else
		{
			groupAssignments = new List<AssignedSubject> { assignment };
		}

		var readMetrics = await BuildSubjectAssignmentReadMetricsAsync(groupAssignments, assignment.StandardId);

		ElectiveGroup? electiveGroup = null;
		if (assignment.ElectiveGroupId.HasValue)
		{
			electiveGroup = await electiveGroupRepository.FindAsync(assignment.ElectiveGroupId.Value);
		}

		// AssignedSubjectTeacher stores HR employee IDs. Resolve employees first,
		// then their linked identity users, so profile data is joined using the
		// correct identifier domain without introducing per-teacher queries.
		var allTeacherIds = groupAssignments
			.SelectMany(a => a.Teachers)
			.Select(t => t.TeacherId)
			.Distinct()
			.ToList();
		var employeesById = allTeacherIds.Count > 0
			? (await employeeRepository.GetListAsync(employee => allTeacherIds.Contains(employee.Id)))
				.ToDictionary(employee => employee.Id)
			: new Dictionary<Guid, Employee>();
		var identityUserIds = employeesById.Values
			.Where(employee => employee.UserId.HasValue)
			.Select(employee => employee.UserId!.Value)
			.Concat(allTeacherIds)
			.Distinct()
			.ToList();
		var identityUsersById = identityUserIds.Count > 0
			? (await userRepository.GetListByIdsAsync(identityUserIds)).ToDictionary(user => user.Id)
			: new Dictionary<Guid, IdentityUser>();
		var experienceAsOf = DateOnly.FromDateTime(Clock.Now);

		var first = groupAssignments.First();

		return new SubjectAssignmentDto
		{
			Id = first.Id,
			Status = first.Status,
			SubjectType = first.SubjectType,
			ElectiveGroupId = first.ElectiveGroupId,
			ElectiveGroupName = electiveGroup?.Name,
			Color = electiveGroup?.Color ?? first.Subject?.Color,
			Subjects = groupAssignments.Select(a =>
			{
				var metrics = GetReadMetrics(readMetrics, a);
				var primaryTeacherEntry = a.Teachers.FirstOrDefault(t => t.TeacherType == SubjectTeacherType.Primary);
				var secondaryTeacherEntries = a.Teachers.Where(t => t.TeacherType == SubjectTeacherType.Secondary).ToList();
				var teachers = a.Teachers
					.OrderBy(teacher => teacher.TeacherType)
					.ThenBy(teacher => teacher.TeacherId)
					.Select(teacher => BuildTeacherInfo(
						teacher.TeacherId,
						employeesById,
						identityUsersById,
						experienceAsOf))
					.ToList();
				return new SubjectAssignmentDetailResponseDto
				{
					AssignedSubjectId = a.Id,
					SubjectId = a.SubjectId,
					SubjectName = a.Subject?.Name,
					SubjectCode = a.SubjectCode,
					Color = a.Subject?.Color,
					SubjectType = a.SubjectType,
					ElectiveGroupId = a.ElectiveGroupId,
					Teachers = teachers,
					PrimaryTeacher = primaryTeacherEntry == null
						? null
						: BuildTeacherInfo(
							primaryTeacherEntry.TeacherId,
							employeesById,
							identityUsersById,
							experienceAsOf),
					SecondaryTeachers = secondaryTeacherEntries
						.Select(teacher => BuildTeacherInfo(
							teacher.TeacherId,
							employeesById,
							identityUsersById,
							experienceAsOf))
						.ToList(),
					LearningGoals = a.LearningGoals,
					Prerequisites = a.Prerequisites,
					Description = a.Description,
					Documents = a.Documents.Select(d => d.BlobName).ToList(),
					WeeklyPeriods = metrics.WeeklyPeriods,
					DifficultyLevel = a.DifficultyLevel,
					SubjectGroup = a.SubjectGroup,
					IsAiSuggested = a.IsAiSuggested,
					IsCopiedFromPreviousYear = a.IsCopiedFromPreviousYear,
					SetupHealthScore = metrics.SetupHealthScore,
					ChaptersCount = a.Chapters.Count,
					LastUpdatedAt = a.LastModificationTime ?? a.CreationTime,
				};
			}).ToList()
		};
	}

	public async Task<SubjectScheduleBreakdownDto> GetScheduleBreakdownAsync(Guid assignmentId)
	{
		var query = await assignmentRepository.WithDetailsAsync(assignment => assignment.Teachers);
		var assignment = await AsyncExecuter.FirstOrDefaultAsync(
			query.Where(candidate => candidate.Id == assignmentId))
			?? throw new Volo.Abp.Domain.Entities.EntityNotFoundException(
				typeof(AssignedSubject), assignmentId);

		await EnsureCurrentUserCanAccessAssignmentAsync(
			assignment,
			operation: "subject-assignment-read");

		if (await userScopeAccessService.CurrentUserHasTenantWideScopeAsync())
		{
			return await scheduleBreakdownQueryService.GetAsync(assignment);
		}

		var scope = await userScopeAccessService.GetCurrentUserScopeAsync();
		var allowedTeacherIds = new HashSet<Guid>();
		if (CurrentUser.Id.HasValue)
		{
			allowedTeacherIds.UnionWith(
				await reportingManagerAccessService.GetReporteeEmployeeIdsAsync(CurrentUser.Id.Value));
		}
		var currentEmployeeId = await GetCurrentEmployeeIdAsync();
		if (currentEmployeeId.HasValue)
		{
			allowedTeacherIds.Add(currentEmployeeId.Value);
		}

		return await scheduleBreakdownQueryService.GetAsync(
			assignment,
			scope.DivisionIds,
			allowedTeacherIds);
	}

	private static TeacherInfoDto BuildTeacherInfo(
		Guid teacherId,
		IReadOnlyDictionary<Guid, Employee> employeesById,
		IReadOnlyDictionary<Guid, IdentityUser> identityUsersById,
		DateOnly experienceAsOf)
	{
		employeesById.TryGetValue(teacherId, out var employee);
		var identityUserId = employee?.UserId ?? teacherId;
		identityUsersById.TryGetValue(identityUserId, out var identityUser);
		var employeeName = employee?.EmployeeName;

		return new TeacherInfoDto
		{
			Id = teacherId.ToString(),
			Name = !string.IsNullOrWhiteSpace(employeeName)
				? employeeName
				: $"{identityUser?.Name} {identityUser?.Surname}".Trim(),
			EmployeeCode = employee?.EmployeeCode,
			Email = !string.IsNullOrWhiteSpace(employee?.Email)
				? employee.Email
				: identityUser?.Email,
			Experience = FormatExperience(employee, experienceAsOf)
		};
	}

	private static string? FormatExperience(Employee? employee, DateOnly asOf)
	{
		if (employee == null)
		{
			return null;
		}

		var periods = employee.WorkExperiences
			.Where(experience => experience.FromDate.HasValue)
			.Select(experience => (
				Start: experience.FromDate!.Value,
				End: experience.ToDate.HasValue && experience.ToDate.Value < asOf
					? experience.ToDate.Value
					: asOf))
			.ToList();
		if (employee.DateOfJoining.HasValue)
		{
			periods.Add((employee.DateOfJoining.Value, asOf));
		}

		var validPeriods = periods.Where(period => period.End >= period.Start).ToList();
		if (validPeriods.Count == 0)
		{
			return null;
		}

		var totalMonths = validPeriods.Sum(period => GetCompletedMonths(period.Start, period.End));
		if (totalMonths == 0)
		{
			return "Less than 1 month";
		}

		var years = totalMonths / 12;
		var months = totalMonths % 12;
		var parts = new List<string>();
		if (years > 0)
		{
			parts.Add($"{years} {(years == 1 ? "year" : "years")}");
		}
		if (months > 0)
		{
			parts.Add($"{months} {(months == 1 ? "month" : "months")}");
		}

		return string.Join(" ", parts);
	}

	private static int GetCompletedMonths(DateOnly start, DateOnly end)
	{
		var months = ((end.Year - start.Year) * 12) + end.Month - start.Month;
		if (end.Day < start.Day)
		{
			months--;
		}

		return Math.Max(months, 0);
	}
}
