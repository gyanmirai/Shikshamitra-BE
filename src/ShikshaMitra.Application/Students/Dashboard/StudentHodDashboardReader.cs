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

	public async Task<StudentHodDashboardDto> ReadAsync(AcademicYear year, Guid? subjectId, Guid? standardId, Guid? divisionId,
		DateOnly? requestedDate, DateOnly? from = null, DateOnly? to = null)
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
		var yearStart = DateOnly.FromDateTime(year.StartDate);
		var yearEnd = DateOnly.FromDateTime(year.EndDate);
		var insideYear = date >= yearStart && date <= yearEnd;
		if ((from.HasValue || to.HasValue) && (from is not { } first || to is not { } last ||
			first < yearStart || last > yearEnd || last > today || last < first || last.DayNumber - first.DayNumber >= 31))
			throw new AbpValidationException("Choose both dates within the academic year and school date, for up to 31 days.",
				[new ValidationResult("Choose a valid attendance date range of up to 31 days.", ["from", "to"])]);

		var (department, reportees) = await ReadTeamAsync();
		var paths = await ReadPathsAsync(year.Id, reportees.Select(teacher => teacher.Id).ToArray());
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
		var teachers = await ReadSelectedTeachersAsync(selected, reportees);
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
					new StudentHodDashboardTaskDto(task.Id, task.Title, task.Kind, task.PendingCount)).ToArray())
			{
				Teachers = teachers[path], BehindChapterItems = metrics?.BehindChapterItems
			};
		}).ToArray();
		result.ReportingTeachers = result.Rows.SelectMany(row => row.Teachers).DistinctBy(teacher => teacher.Id)
			.OrderBy(teacher => teacher.Name).ThenBy(teacher => teacher.Id).ToArray();
		if (canViewAttendance && selected.Length != 0)
		{
			var registerPaths = selected.Select(path => (path.Display.StandardId, path.Display.DivisionId)).Distinct().ToArray();
			var snapshots = from.HasValue && to.HasValue
				? await attendance.ReadRangeAsync(year.Id, registerPaths, from.Value.ToDateTime(TimeOnly.MinValue), to.Value.ToDateTime(TimeOnly.MinValue))
				: [];
			result.AttendanceTrend = snapshots.Select(snapshot =>
			{
				var unresolved = snapshot.Registers.Any(register => register.Provisional);
				return new StudentHodDashboardAttendancePointDto(DateOnly.FromDateTime(snapshot.Date),
					unresolved ? null : snapshot.Registers.Count(register => register.ExpectedStudents > 0 || register.Status is "submitted" or "review"),
					unresolved ? null : snapshot.Registers.Count(register => register.Status is "submitted" or "review"));
			}).ToArray();
			if (insideYear)
			{
				var states = snapshots.SingleOrDefault(snapshot => snapshot.Date == date.ToDateTime(TimeOnly.MinValue))?.Registers
					?? await attendance.ReadAsync(year.Id, registerPaths, date.ToDateTime(TimeOnly.MinValue));
				result.Registers = await ReadRegistersAsync(year.Id, date, selected, states);
			}
		}
		return result;
	}

	private async Task<(string? Department, StudentHodDashboardTeacherDto[] Reportees)> ReadTeamAsync()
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
			.Where(employee => Enumerable.Contains(visited, employee.Id))
			.Select(employee => new { employee.Id, employee.FirstName, employee.LastName }));
		return (manager.Department?.Trim(), reportees.Select(employee => new StudentHodDashboardTeacherDto(employee.Id,
			string.Join(" ", new[] { employee.FirstName, employee.LastName }.Where(name => !string.IsNullOrWhiteSpace(name)))))
			.ToArray());
	}

	private async Task<Dictionary<Path, StudentHodDashboardTeacherDto[]>> ReadSelectedTeachersAsync(Path[] selected,
		StudentHodDashboardTeacherDto[] reportees)
	{
		if (selected.Length == 0) return [];
		var teacherIds = reportees.Select(teacher => teacher.Id).ToArray();
		var byId = reportees.ToDictionary(teacher => teacher.Id);
		var subjectAssignments = selected.Select(path => path.AssignedSubjectId).Distinct().ToArray();
		var divisionIds = selected.Select(path => path.Display.DivisionId).Distinct().ToArray();
		var subjectIds = selected.Select(path => path.Display.SubjectId).Distinct().ToArray();
		var classWide = await AsyncExecuter.ToListAsync((await assignedSubjects.GetQueryableAsync())
			.Where(assigned => assigned.TenantId == CurrentTenant.Id && Enumerable.Contains(subjectAssignments, assigned.Id))
			.SelectMany(assigned => assigned.Teachers, (assigned, teacher) => new { AssignedSubjectId = assigned.Id, teacher.TeacherId, teacher.TenantId })
			.Where(teacher => teacher.TenantId == CurrentTenant.Id && Enumerable.Contains(teacherIds, teacher.TeacherId)));
		var allocated = await AsyncExecuter.ToListAsync((await allocations.GetQueryableAsync())
			.Where(allocation => !allocation.IsDeleted && Enumerable.Contains(divisionIds, allocation.DivisionId) && Enumerable.Contains(subjectIds, allocation.SubjectId))
			.SelectMany(allocation => allocation.Teachers, (allocation, teacher) => new { allocation.StandardId, allocation.DivisionId, allocation.SubjectId, teacher.TeacherId, teacher.IsDeleted })
			.Where(teacher => !teacher.IsDeleted && Enumerable.Contains(teacherIds, teacher.TeacherId)));
		var bySubject = classWide.ToLookup(teacher => teacher.AssignedSubjectId, teacher => teacher.TeacherId);
		var byPath = allocated.ToLookup(teacher => (teacher.StandardId, teacher.DivisionId, teacher.SubjectId), teacher => teacher.TeacherId);
		return selected.ToDictionary(path => path, path => bySubject[path.AssignedSubjectId]
			.Concat(byPath[(path.Display.StandardId, path.Display.DivisionId, path.Display.SubjectId)])
			.Distinct().Select(id => byId[id]).OrderBy(teacher => teacher.Name).ThenBy(teacher => teacher.Id).ToArray());
	}

	private async Task<Path[]> ReadPathsAsync(Guid yearId, Guid[] reportees)
	{
		if (reportees.Length == 0) return [];
		var tenantId = CurrentTenant.Id;
		var allowed = await scope.ApplyCurrentUserDivisionScopeAsync(await divisions.GetQueryableAsync(), yearId);
		var teamAllocations = (await allocations.GetQueryableAsync())
			.Where(allocation => !allocation.IsDeleted && allocation.Teachers.Any(teacher => !teacher.IsDeleted && Enumerable.Contains(reportees, teacher.TeacherId)));
		var query = from division in allowed
			join assigned in await assignedSubjects.GetQueryableAsync() on division.StandardId equals assigned.StandardId
			let standard = division.Standard
			let medium = standard.EducationMediumStage.EducationMedium
			where assigned.TenantId == tenantId && assigned.Subject.TenantId == tenantId &&
				assigned.Subject.EducationMediumId == medium.Id &&
				assigned.Status != SubjectStatus.Archived && assigned.Status != SubjectStatus.Inactive &&
				(assigned.Teachers.Any(teacher => teacher.TenantId == tenantId && Enumerable.Contains(reportees, teacher.TeacherId)) ||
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

	private async Task<List<StudentHodDashboardRegisterDto>> ReadRegistersAsync(Guid yearId, DateOnly date, Path[] selected,
		IReadOnlyList<AttendanceDailyRegisterState> states)
	{
		var paths = selected.DistinctBy(path => path.Display.DivisionId).ToDictionary(path => path.Display.DivisionId);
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
