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
	private static bool CanAccessExam(
		Exam exam,
		Standard standard,
		EducationMediumStage stage,
		UserScopeContext scope)
		=> CanAccessExam(exam.StandardId, standard.EducationMediumStageId, stage.EducationMediumId,
			exam.ExamDivisions.Select(division => division.DivisionId), scope);

	internal static bool CanAccessExam(Guid standardId, Guid stageId, Guid mediumId,
		IEnumerable<Guid> divisionIds, UserScopeContext scope)
	{
		if (scope.IsAdmin || scope.HasWildcardAcademicYear)
		{
			return true;
		}

		if (divisionIds.Any(divisionId => scope.DivisionIds.Contains(divisionId)))
		{
			return true;
		}

		if (scope.WildcardDivisionStandardIds.Contains(standardId) ||
			(scope.HasWildcardStandard && scope.WildcardStandardMediumStageIds.Contains(stageId)) ||
			(scope.HasWildcardMediumStage && scope.WildcardMediumStageMediumIds.Contains(mediumId)))
		{
			return true;
		}

		return scope.HasWildcardMedium && scope.MediumIds.Contains(mediumId);
	}

	internal async Task EnsureCanAccessExamAsync(Exam exam)
	{
		var scope = await userScopeAccessService.GetCurrentUserScopeAsync();
		if (scope.IsAdmin)
		{
			return;
		}

		var (stageId, mediumId) = await GetStandardScopeIdsAsync(exam.StandardId);
		if (CanAccessExam(exam.StandardId, stageId, mediumId, exam.ExamDivisions.Select(division => division.DivisionId), scope) ||
			await CurrentUserIsPrimaryTeacherForAllSubjectsAsync(
				exam.StandardId,
				exam.ExamSubjects.Select(subject => subject.SubjectId).ToList()))
		{
			return;
		}

		throw new BusinessException(UserScopeErrorCodes.AccessDenied);
	}

	private Task EnsureCanManageExamAsync(Exam exam) =>
		EnsureCanAccessClassDivisionsAsync(exam.StandardId, exam.ExamDivisions.Select(division => division.DivisionId).ToArray(),
			exam.ExamSubjects.Select(subject => subject.SubjectId).ToArray());

	private async Task EnsureCanAccessClassDivisionsAsync(
		Guid standardId,
		IReadOnlyCollection<Guid> divisionIds,
		IReadOnlyCollection<Guid> subjectIds)
	{
		var scope = await userScopeAccessService.GetCurrentUserScopeAsync();
		if (scope.IsAdmin)
		{
			return;
		}

		var canAccessEveryDivision = await LazyServiceProvider.LazyGetRequiredService<ExamDivisionScopeAccess>()
			.CoversAsync(standardId, divisionIds, scope);

		if (canAccessEveryDivision ||
			await CurrentUserIsPrimaryTeacherForAllSubjectsAsync(standardId, subjectIds))
		{
			return;
		}

		throw new BusinessException(UserScopeErrorCodes.AccessDenied);
	}

	private async Task EnsureExamClassDivisionsAsync(Guid standardId, IReadOnlyCollection<Guid> divisionIds)
	{
		var ids = divisionIds.Distinct().ToArray();
		var tenantId = CurrentTenant.Id;
		var divisions = await divisionRepository.GetQueryableAsync();
		if (await AsyncExecuter.CountAsync(divisions.Where(division => division.StandardId == standardId &&
				division.TenantId == tenantId && Enumerable.Contains(ids, division.Id))) != ids.Length)
			throw new BusinessException("Academic:Exam:DivisionDoesNotBelongToClass");
	}

	private async Task<bool> CurrentUserIsPrimaryTeacherForAllSubjectsAsync(
		Guid standardId,
		IReadOnlyCollection<Guid> subjectIds)
	{
		var requestedSubjectIds = subjectIds
			.Where(subjectId => subjectId != Guid.Empty)
			.ToHashSet();
		if (requestedSubjectIds.Count == 0)
		{
			return false;
		}

		var primaryTeacherSubjects = await GetCurrentPrimaryTeacherSubjectIdsByStandardAsync([standardId]);
		return primaryTeacherSubjects.TryGetValue(standardId, out var allocatedSubjectIds) &&
			requestedSubjectIds.IsSubsetOf(allocatedSubjectIds);
	}

	internal async Task<Dictionary<Guid, HashSet<Guid>>> GetCurrentPrimaryTeacherSubjectIdsByStandardAsync(
		IReadOnlyCollection<Guid> standardIds)
	{
		if (!CurrentUser.Id.HasValue || standardIds.Count == 0)
		{
			return new Dictionary<Guid, HashSet<Guid>>();
		}

		var currentEmployee = await employeeRepository.FirstOrDefaultAsync(
			employee => employee.UserId == CurrentUser.Id.Value);
		if (currentEmployee == null)
		{
			return new Dictionary<Guid, HashSet<Guid>>();
		}

		var uniqueStandardIds = standardIds.Distinct().ToList();
		var assignmentsWithTeachersQuery = await assignmentRepository.WithDetailsAsync(
			assignment => assignment.Teachers);
		var primaryTeacherAssignments = await AsyncExecuter.ToListAsync(
			assignmentsWithTeachersQuery
				.Where(assignment =>
					uniqueStandardIds.Contains(assignment.StandardId) &&
					assignment.Status == SubjectStatus.Published &&
					assignment.Teachers.Any(teacher =>
						teacher.TeacherType == SubjectTeacherType.Primary &&
						teacher.TeacherId == currentEmployee.Id))
				.Select(assignment => new { assignment.StandardId, assignment.SubjectId })
				.Distinct());

		return primaryTeacherAssignments
			.GroupBy(assignment => assignment.StandardId)
			.ToDictionary(
				group => group.Key,
				group => group.Select(assignment => assignment.SubjectId).ToHashSet());
	}

	private static bool PrimaryTeacherCanAccessExam(
		Exam exam,
		IReadOnlyDictionary<Guid, HashSet<Guid>> primaryTeacherSubjects)
		=> PrimaryTeacherCanAccessExam(exam.StandardId, exam.ExamSubjects.Select(subject => subject.SubjectId), primaryTeacherSubjects);

	private static bool PrimaryTeacherCanAccessExam(Guid standardId, IEnumerable<Guid> subjectIds,
		IReadOnlyDictionary<Guid, HashSet<Guid>> primaryTeacherSubjects)
	{
		var examSubjectIds = subjectIds.ToHashSet();
		return examSubjectIds.Count > 0 &&
			primaryTeacherSubjects.TryGetValue(standardId, out var allocatedSubjectIds) &&
			examSubjectIds.IsSubsetOf(allocatedSubjectIds);
	}
}
