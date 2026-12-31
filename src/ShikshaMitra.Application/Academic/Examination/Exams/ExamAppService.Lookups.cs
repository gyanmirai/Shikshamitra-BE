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
	private async Task<DateTime> GetExamSchoolTimeAsync()
	{
		var timeZone = await LazyServiceProvider
			.LazyGetRequiredService<ShikshaMitra.Communication.Notifications.NotificationSchoolTimeZone>().GetAsync();
		return TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, timeZone);
	}

	// ─── 12. Get Audit Logs ────────────────────────────────────────────────────

	[Authorize(ShikshaMitraSubmodulePermissions.Academics.Examination_RecordMarks.View)]
	public async Task<List<GradeEntryAuditLogDto>> GetAuditLogsAsync(Guid examId, Guid subjectId, Guid divisionId)
	{
		await EnsureMarksWorkflowTargetAsync(examId, subjectId, divisionId);
		var result = new List<GradeEntryAuditLogDto>();

		var marks = (await examMarkRepository.GetQueryableAsync()).Where(m =>
			m.ExamId == examId && m.SubjectId == subjectId && m.DivisionId == divisionId);
		var markCount = await AsyncExecuter.CountAsync(marks);
		var lastMark = await AsyncExecuter.FirstOrDefaultAsync(marks
			.OrderByDescending(mark => mark.LastModificationTime ?? mark.CreationTime)
			.Select(mark => new { Timestamp = mark.LastModificationTime ?? mark.CreationTime, ActorId = mark.LastModifierId ?? mark.CreatorId }));

		var state = (await examMarksWorkflowStateRepository.GetListAsync(
			w => w.ExamId == examId && w.SubjectId == subjectId && w.DivisionId == divisionId))
			.FirstOrDefault();

		var userIds = new List<Guid>();
		if (lastMark?.ActorId is Guid actorId) userIds.Add(actorId);
		if (state?.LastModifierId is Guid modifierId) userIds.Add(modifierId);
		else if (state?.CreatorId is Guid creatorId && await AsyncExecuter.AnyAsync(marks.Where(mark => (mark.LastModifierId ?? mark.CreatorId) == creatorId)))
			userIds.Add(creatorId);
		var users = await AsyncExecuter.ToListAsync((await identityUserRepository.GetQueryableAsync())
			.Where(user => userIds.Contains(user.Id)).Select(user => new { user.Id, Name = user.Name ?? user.UserName }));
		var userDict = users.ToDictionary(user => user.Id, user => user.Name);

		string GetUserName(Guid? id) => id.HasValue && userDict.TryGetValue(id.Value, out var name) ? name : "System";

		if (state != null)
		{
			result.Add(new GradeEntryAuditLogDto
			{
				Timestamp = state.LastModificationTime ?? state.CreationTime,
				Action = "Workflow Status Transition",
				ChangedBy = GetUserName(state.LastModifierId ?? state.CreatorId),
				Details = $"Workflow transitioned to status {state.Status}. Notes: {state.ReviewerNote ?? state.UnlockReason ?? "None"}"
			});
		}

		if (lastMark != null)
		{
			result.Add(new GradeEntryAuditLogDto
			{
				Timestamp = lastMark.Timestamp,
				Action = "Marks Modified",
				ChangedBy = GetUserName(lastMark.ActorId),
				Details = $"Latest changes applied to student records. Active count of records: {markCount}."
			});
		}

		return result;
	}

	public async Task<List<SubjectAssignmentGroupDto>> GetSubjectsLookupAsync(Guid classId, List<Guid> divisionIds)
	{
		var assignmentsQuery = await assignmentRepository.GetQueryableAsync();
		var classAssignmentsQuery = assignmentsQuery.Where(a =>
			a.StandardId == classId &&
			a.Status == SubjectStatus.Published);
		var scopedAssignmentsQuery = await userScopeAccessService.ApplyCurrentUserScopeAsync(classAssignmentsQuery);

		var assignedSubjectIds = await GetCurrentTeacherAssignedSubjectIdsAsync(classId, divisionIds);
		if (assignedSubjectIds.Count > 0)
		{
			scopedAssignmentsQuery = scopedAssignmentsQuery
				.Concat(classAssignmentsQuery.Where(assignment => assignedSubjectIds.Contains(assignment.Id)))
				.Distinct();
		}

		var assignments = await AsyncExecuter.ToListAsync(scopedAssignmentsQuery);

		var groupedAssignments = new List<SubjectAssignmentGroupDto>();

		var groupedByElective = assignments
			.Where(a => a.SubjectType == SubjectType.Elective && a.ElectiveGroupId.HasValue)
			.GroupBy(a => a.ElectiveGroupId)
			.ToList();

		var coreSubjects = assignments
			.Where(a => a.SubjectType == SubjectType.Core || (a.SubjectType == SubjectType.Elective && !a.ElectiveGroupId.HasValue))
			.ToList();

		var subjectIds = assignments.Select(x => x.SubjectId).Distinct().ToList();
		var subjectsDict = (await subjectRepository.GetListAsync(s => subjectIds.Contains(s.Id)))
						   .ToDictionary(s => s.Id);

		var electiveGroupIds = assignments.Where(x => x.ElectiveGroupId.HasValue).Select(x => x.ElectiveGroupId!.Value).Distinct().ToList();
		var electiveGroupsDict = (await electiveGroupRepository.GetListAsync(g => electiveGroupIds.Contains(g.Id)))
								 .ToDictionary(g => g.Id);

		var academicMediumId = await GetAcademicMediumIdForStandardAsync(classId);
		var validDivisionIds = (divisionIds ?? new List<Guid>()).Where(id => id != Guid.Empty).Distinct().ToList();

		var students = new List<Student>();
		var selections = new List<StudentElectiveSelection>();

		if (validDivisionIds.Count > 0)
		{
			students = await studentRepository.GetListAsync(s =>
				s.AcademicMediumId == academicMediumId &&
				s.StandardId == classId &&
				s.DivisionId.HasValue &&
				validDivisionIds.Contains(s.DivisionId.Value) &&
				s.Status == StudentLifeCycleStatusEnum.Enrolled &&
				s.AdmissionApprovalStatus == StudentEnrollmentApprovalState.Approved &&
				!s.IsDeleted);

			if (students.Count > 0 && electiveGroupIds.Count > 0)
			{
				var studentIds = students.Select(s => s.Id).ToList();
				selections = await studentElectiveSelectionRepository.GetListAsync(s =>
					studentIds.Contains(s.StudentId) &&
					electiveGroupIds.Contains(s.ElectiveGroupId));
			}
		}

		foreach (var coreAssignment in coreSubjects)
		{
			subjectsDict.TryGetValue(coreAssignment.SubjectId, out var subject);

			groupedAssignments.Add(new SubjectAssignmentGroupDto
			{
				Id = coreAssignment.Id,
				SubjectType = coreAssignment.SubjectType,
				Status = coreAssignment.Status,
				Color = subject?.Color,
				IsDisabled = false,
				DisabledReason = null,
				Subjects = new List<SubjectLiteDto>
				{
					new SubjectLiteDto
					{
						SubjectType = coreAssignment.SubjectType,
						SubjectId = coreAssignment.SubjectId,
						SubjectName = subject?.Name ?? "",
						SubjectCode = coreAssignment.SubjectCode ?? "",
						Color = subject?.Color ?? ""
					}
				}
			});
		}

		foreach (var group in groupedByElective)
		{
			var first = group.First();
			var egId = first.ElectiveGroupId!.Value;
			electiveGroupsDict.TryGetValue(egId, out var electiveGroup);

			bool isElectiveReady = true;
			string? disabledReason = null;

			if (validDivisionIds.Count == 0)
			{
				isElectiveReady = false;
				disabledReason = "Please select a division first.";
			}
			else if (students.Count > 0)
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
						.Where(s => s.ElectiveGroupId == egId && divisionStudentIds.Contains(s.StudentId))
						.ToList();

					var isReady = divisionSelections.Count == divisionStudentIds.Count && divisionSelections.All(s => s.IsLocked);
					if (!isReady)
					{
						isElectiveReady = false;
						disabledReason = "This subject is not finalized from class management.";
						break;
					}
				}
			}

			groupedAssignments.Add(new SubjectAssignmentGroupDto
			{
				Id = first.Id,
				SubjectType = SubjectType.Elective,
				Status = first.Status,
				ElectiveGroupId = first.ElectiveGroupId,
				ElectiveGroupName = electiveGroup?.Name,
				Color = electiveGroup?.Color,
				IsDisabled = !isElectiveReady,
				DisabledReason = disabledReason,
				Subjects = group.Select(a =>
				{
					subjectsDict.TryGetValue(a.SubjectId, out var sub);
					return new SubjectLiteDto
					{
						SubjectType = a.SubjectType,
						SubjectId = a.SubjectId,
						SubjectName = sub?.Name ?? "",
						SubjectCode = a.SubjectCode ?? "",
						Color = sub?.Color ?? ""
					};
				}).ToList()
			});
		}

		return groupedAssignments;
	}

	private async Task<HashSet<Guid>> GetCurrentTeacherAssignedSubjectIdsAsync(
		Guid classId,
		IReadOnlyCollection<Guid>? divisionIds)
	{
		if (!CurrentUser.Id.HasValue || CurrentUser.Roles.Any(role =>
			string.Equals(role, "admin", StringComparison.OrdinalIgnoreCase) ||
			string.Equals(role, "administrator", StringComparison.OrdinalIgnoreCase)))
		{
			return new HashSet<Guid>();
		}

		var currentEmployee = await employeeRepository.FirstOrDefaultAsync(
			employee => employee.UserId == CurrentUser.Id.Value);
		if (currentEmployee == null)
		{
			return new HashSet<Guid>();
		}

		var assignmentsWithTeachersQuery = await assignmentRepository.WithDetailsAsync(
			assignment => assignment.Teachers);
		var assignedSubjectIds = (await AsyncExecuter.ToListAsync(
			assignmentsWithTeachersQuery.Where(assignment =>
				assignment.StandardId == classId &&
				assignment.Status == SubjectStatus.Published &&
				assignment.Teachers.Any(teacher => teacher.TeacherId == currentEmployee.Id))))
			.Select(assignment => assignment.Id)
			.ToHashSet();

		var validDivisionIds = (divisionIds ?? Array.Empty<Guid>())
			.Where(id => id != Guid.Empty)
			.ToHashSet();
		var allocations = await teacherSubjectAllocationRepository.GetListAsync(allocation =>
			allocation.StandardId == classId &&
			(!validDivisionIds.Any() || validDivisionIds.Contains(allocation.DivisionId)) &&
			allocation.Teachers.Any(teacher => teacher.TeacherId == currentEmployee.Id));
		var allocatedSubjectIds = allocations.Select(allocation => allocation.SubjectId).ToHashSet();

		if (allocatedSubjectIds.Count > 0)
		{
			var allocatedAssignmentIds = await AsyncExecuter.ToListAsync(
				assignmentsWithTeachersQuery
					.Where(assignment =>
						assignment.StandardId == classId &&
						assignment.Status == SubjectStatus.Published &&
						allocatedSubjectIds.Contains(assignment.SubjectId))
					.Select(assignment => assignment.Id));
			assignedSubjectIds.UnionWith(allocatedAssignmentIds);
		}

		return assignedSubjectIds;
	}

	private sealed record NormalizedExamSubjectSchedule(
		Guid SubjectId,
		Guid? ElectiveGroupId,
		string? Notes,
		DateTime? ExamDate,
		DateTime? StartTime,
		DateTime? EndTime,
		double? TotalMarks,
		double? PassingMarks,
		Guid? GradeScalingId);
}
