using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Academic.Curriculum;
using ShikshaMitra.Common;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Students.Attendance;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.TenantSettings.Divisions;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Validation;
using A = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Academics;
using P = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Students;

namespace ShikshaMitra.Students.Dashboard;

[RemoteService(false)]
public class StudentHodDashboardReader(IUserScopeResolutionRepository scopeRepository, IRepository<Employee, Guid> employees,
	IRepository<Division, Guid> divisions, IRepository<TeacherSubjectAllocation, Guid> allocations,
	IRepository<AssignedSubject, Guid> assignedSubjects, StudentScopeAccessService scope,
	StudentHodAcademicProgressReader progress, AttendancePolicyResolver attendancePolicies,
	AttendanceDailyRegisterProjection attendance, AttendanceWorkspaceAccessService workspace) : ApplicationService
{
	private sealed record Path(StudentHodDashboardPathDto Display, Guid BoardId, Guid AssignedSubjectId);

	public async Task<StudentHodDashboardDto> ReadAsync(AcademicYear year, Guid? subjectId, Guid? standardId, Guid? divisionId, DateOnly? requestedDate)
	{
		var canViewAttendance = await AuthorizationService.IsGrantedAsync(P.Attendance_MarkAttendance.View) &&
			await AuthorizationService.IsGrantedAsync(ShikshaMitraSubModulePermissions.Attendance);
		var canViewProgress = await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.ClassManagement.ChaptersProgress.View) &&
			await AuthorizationService.IsGrantedAsync(ShikshaMitraSubModulePermissions.Chapters) &&
			await AuthorizationService.IsGrantedAsync(ShikshaMitraModulePermissions.ClassManagement);
		var canViewEvaluations = await AuthorizationService.IsGrantedAsync(A.HomeworkAndAssignment_AssessmentAndFeedback.View) &&
			await AuthorizationService.IsGrantedAsync(A.HomeworkAndAssignment_LearningTasks.View) &&
			await AuthorizationService.IsGrantedAsync(ShikshaMitraSubModulePermissions.HomeworkAssignment) &&
			await AuthorizationService.IsGrantedAsync(ShikshaMitraModulePermissions.Academics);

		var now = Clock.Now;
		var policy = await attendancePolicies.ResolveAsync(year.Id, now.Date);
		var today = DateOnly.FromDateTime(AttendanceSchoolDate.Today(policy.Options, now));
		var date = requestedDate ?? today;
		if (date > today)
			throw new AbpValidationException("Choose today or an earlier attendance date.",
				[new ValidationResult("Choose today or an earlier attendance date.", ["date"])]);
		var insideYear = date >= DateOnly.FromDateTime(year.StartDate) && date <= DateOnly.FromDateTime(year.EndDate);

		var (department, reportees) = await ReadTeamAsync();
		var paths = await ReadPathsAsync(year.Id, reportees);
		var selected = paths.Where(path =>
			(!subjectId.HasValue || path.Display.SubjectId == subjectId) &&
			(!standardId.HasValue || path.Display.StandardId == standardId) &&
			(!divisionId.HasValue || path.Display.DivisionId == divisionId)).ToArray();
		var result = new StudentHodDashboardDto
		{
			DepartmentName = department, SchoolToday = today, Date = date,
			CanViewAttendance = canViewAttendance, CanViewProgress = canViewProgress, CanViewEvaluations = canViewEvaluations,
			AttendanceAvailability = insideYear ? "available" : "outsideYear",
			Options = paths.Select(path => path.Display).ToArray()
		};
		var academic = await progress.ReadAsync(year.Id, selected.Select(path => new StudentHodAcademicPath(path.Display.StandardId,
			path.Display.DivisionId, path.Display.SubjectId, path.Display.MediumId, path.AssignedSubjectId)).ToArray(),
			canViewProgress, canViewEvaluations);
		result.Rows = selected.Select(path =>
		{
			var row = path.Display;
			var metrics = academic.GetValueOrDefault((row.StandardId, row.DivisionId, row.SubjectId));
			return new StudentHodDashboardRowDto(row.StandardId, row.StandardName, row.DivisionId, row.DivisionName, row.SubjectId,
				row.SubjectName, row.MediumId, row.MediumName, row.BoardName, metrics?.CompletedChapters, metrics?.TotalChapters,
				metrics?.PendingEvaluations, metrics?.BehindChapters, metrics?.PendingTasks?.Select(task =>
					new StudentHodDashboardTaskDto(task.Id, task.Title, task.Kind, task.PendingCount)).ToArray());
		}).ToArray();
		if (canViewAttendance && insideYear && selected.Length != 0)
			result.Registers = await ReadRegistersAsync(year.Id, date, selected);
		return result;
	}

	private async Task<(string? Department, Guid[] Reportees)> ReadTeamAsync()
	{
		var userId = CurrentUser.Id!.Value;
		var tenantId = CurrentTenant.Id;
		var activeEmployees = (await employees.GetQueryableAsync()).Where(employee => employee.TenantId == tenantId &&
			(employee.EmployeeStatusType == null || employee.EmployeeStatusType == EmployeeStatusType.Active));
		var manager = await AsyncExecuter.SingleOrDefaultAsync(activeEmployees.Where(employee => employee.UserId == userId)
			.Select(employee => new { employee.Id, employee.Department }));
		if (manager == null) return (null, []);

		// Read the persisted HR hierarchy so reporting changes affect the next dashboard request.
		var byManager = (await scopeRepository.GetReportingHierarchyAsync()).ToLookup(employee => employee.ReportingManagerId);
		var visited = new HashSet<Guid> { manager.Id };
		var pending = new Queue<Guid>();
		pending.Enqueue(manager.Id);
		while (pending.TryDequeue(out var managerId))
			foreach (var employee in byManager[managerId])
				if (visited.Add(employee.Id)) pending.Enqueue(employee.Id);
		visited.Remove(manager.Id);
		if (visited.Count == 0) return (manager.Department?.Trim(), []);
		var reportees = await AsyncExecuter.ToListAsync(activeEmployees
			.Where(employee => visited.Contains(employee.Id))
			.Select(employee => employee.Id));
		return (manager.Department?.Trim(), reportees.ToArray());
	}

	private async Task<Path[]> ReadPathsAsync(Guid yearId, Guid[] reportees)
	{
		if (reportees.Length == 0) return [];
		var tenantId = CurrentTenant.Id;
		var allowed = await scope.ApplyCurrentUserDivisionScopeAsync(await divisions.GetQueryableAsync(), yearId);
		var teamAllocations = (await allocations.GetQueryableAsync())
			.Where(allocation => allocation.Teachers.Any(teacher => reportees.Contains(teacher.TeacherId)));
		var query = from division in allowed
			join assigned in await assignedSubjects.GetQueryableAsync() on division.StandardId equals assigned.StandardId
			let standard = division.Standard
			let medium = standard.EducationMediumStage.EducationMedium
			where assigned.TenantId == tenantId && assigned.Subject.TenantId == tenantId &&
				assigned.Subject.EducationMediumId == medium.Id &&
				assigned.Status != SubjectStatus.Archived && assigned.Status != SubjectStatus.Inactive &&
				(assigned.Teachers.Any(teacher => reportees.Contains(teacher.TeacherId)) ||
					teamAllocations.Any(allocation => allocation.StandardId == assigned.StandardId &&
						allocation.SubjectId == assigned.SubjectId && allocation.DivisionId == division.Id))
			orderby standard.SortOrder, standard.Name, division.SortOrder, division.Name, assigned.Subject.Name, assigned.Id
			select new
			{
				StandardId = standard.Id, StandardName = standard.Name, DivisionId = division.Id, DivisionName = division.Name,
				assigned.SubjectId, SubjectName = assigned.Subject.DisplayName ?? assigned.Subject.Name, MediumId = medium.Id,
				MediumName = medium.Name, BoardId = medium.EducationBoardId, Board = medium.EducationBoard.Type, AssignedSubjectId = assigned.Id
			};
		return (await AsyncExecuter.ToListAsync(query)).DistinctBy(item => (item.StandardId, item.DivisionId, item.SubjectId))
			.Select(item => new Path(new(item.StandardId, item.StandardName, item.DivisionId, item.DivisionName, item.SubjectId,
				item.SubjectName, item.MediumId, item.MediumName, item.Board.ToString()), item.BoardId, item.AssignedSubjectId)).ToArray();
	}

	private async Task<List<StudentHodDashboardRegisterDto>> ReadRegistersAsync(Guid yearId, DateOnly date, Path[] selected)
	{
		var paths = selected.DistinctBy(path => path.Display.DivisionId).ToDictionary(path => path.Display.DivisionId);
		var states = await attendance.ReadAsync(yearId, paths.Values.Select(path => (path.Display.StandardId, path.Display.DivisionId)).ToArray(),
			date.ToDateTime(TimeOnly.MinValue));
		// Reporting access is for summaries. The existing register page requires a personal class assignment.
		var readable = (await workspace.AssignedClassesAsync(yearId)).Select(item => item.DivisionId).ToHashSet();
		var datedPath = $"/student/attendance/take-attendance?date={date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}";
		return states.Select(state =>
		{
			var path = paths[state.DivisionId];
			var status = state.ExpectedStudents == 0 && state.Status is not ("submitted" or "review") ? "notScheduled" : state.Status;
			var href = status != "notScheduled" && readable.Contains(state.DivisionId)
				? new StudentModuleDashboardFilter(yearId, path.BoardId, path.Display.MediumId, state.StandardId, state.DivisionId).Link(datedPath)
				: null;
			return new StudentHodDashboardRegisterDto(state.StandardId, state.DivisionId, status, state.Provisional, href);
		}).ToList();
	}
}
