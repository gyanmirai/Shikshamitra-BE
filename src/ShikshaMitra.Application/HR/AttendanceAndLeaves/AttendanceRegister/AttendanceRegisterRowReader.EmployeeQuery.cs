using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Common;
using ShikshaMitra.HR.AttendanceAndLeaves.AttendanceRegister;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Security.UserScope;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Linq;
using static ShikshaMitra.HR.AttendanceAndLeaves.AttendanceRegisterProjection;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public partial class AttendanceRegisterRowReader
{
	private async Task<(List<EmployeeProjection> Employees, Dictionary<Guid, string>? YearStageNames)> BuildFilteredEmployeesAsync(
		GetAttendanceRegisterInput input,
		DateOnly startDate,
		DateOnly endDate,
		UserScopeContext scope)
	{
		// Use the same visible parent chain for a school-wide summary and its employee expansion.
		// Keep the assignment order and apply the year when selecting display IDs.
		var displayYear = input is GetGroupedAttendanceRegisterInput { EducationMediumStageId: null } grouped
			&& (!grouped.IncludeDays || grouped.EmployeeId.HasValue)
			&& HrUserScopeAccess.HasHrWideAccess(scope) ? input.AcademicYearId : null;
		var roster = displayYear.HasValue ? await employeeAttendanceRepository.GetRegisterRosterAsync() : default;
		var employees = await LoadFilteredEmployeesAsync(input, startDate, endDate, scope, input.AcademicYearId, roster.Employees);
		if (employees.Count == 0 && ShouldRetryExplicitEmployeeWithoutAcademicYear(input))
		{
			employees = await LoadFilteredEmployeesAsync(input, startDate, endDate, scope, academicYearId: null);
		}

		if (employees.Count == 0)
		{
			return (employees, null);
		}

		var employeeIds = employees.Select(x => x.EmployeeId).ToList();
		var stageLookup = displayYear.HasValue
			? HrEmployeeScopeQueryService.ToStageLookup(await asyncExecuter.ToListAsync(
				HrEmployeeScopeQueryService.StageRows(roster.Assignments, employeeIds)))
			: await hrEmployeeScopeQueryService.Value.BuildEmployeeStageLookupAsync(employeeIds, input.AcademicYearId);
		Dictionary<Guid, string>? yearStageNames = null;
		HashSet<Guid> displayStageIds;
		if (input.EducationMediumStageId is Guid requestedStage)
			displayStageIds = [requestedStage];
		else
		{
			var assignedIds = stageLookup.Values.SelectMany(stages => stages).Distinct().ToList();
			if (displayYear is Guid year)
			{
				// This request already needs the visible stages. Read labels with their IDs
				// so mapping the page needs no second stage query.
				yearStageNames = await Lookups.GetYearStagesAsync(assignedIds, year);
				displayStageIds = yearStageNames.Keys.ToHashSet();
			}
			else
				displayStageIds = await hrEmployeeScopeQueryService.Value.ResolveAccessibleDisplayStagesAsync(assignedIds, scope);
		}
		if (input.EducationMediumStageIds.Count > 0)
		{
			displayStageIds.IntersectWith(input.EducationMediumStageIds);
		}

		foreach (var employee in employees)
		{
			// A recorded punch can override the fallback stage only within the reader's scope and filters.
			var stages = stageLookup.TryGetValue(employee.EmployeeId, out var assignedStages)
				? assignedStages.Where(displayStageIds.Contains).ToList()
				: [];
			employee.AssignedStageIds = stages;
			employee.EducationMediumStageId = input.EducationMediumStageId ??
				stages.Select(stageId => (Guid?) stageId).FirstOrDefault();
		}

		if (input.EducationMediumStageIds.Count > 0)
			employees = employees.Where(x => x.AssignedStageIds.Count > 0).ToList();
		return (employees, yearStageNames);
	}

	private async Task<List<EmployeeProjection>> LoadFilteredEmployeesAsync(
		GetAttendanceRegisterInput input,
		DateOnly startDate,
		DateOnly endDate,
		UserScopeContext scope,
		Guid? academicYearId,
		IQueryable<Employee>? schoolEmployees = null)
	{
		var options = new HrEmployeeScopeOptions
		{
			AcademicYearId = academicYearId,
			EducationMediumStageId = input.EducationMediumStageId,
			ActiveOnOrAfter = startDate,
			JoinedOnOrBefore = endDate,
			TreatNullStatusAsActive = true,
			IncludeUnassignedEmployeesWhenAcademicYearScoped =
				academicYearId.HasValue && !input.EducationMediumStageId.HasValue
		};
		// The validated school-wide roster includes unassigned staff. The year only filters display stages.
		var employeeQuery = schoolEmployees != null
			? HrEmployeeScopedQueryBuilder.ApplyLifecycleFilter(schoolEmployees, options)
			: await hrEmployeeScopeQueryService.Value.BuildScopedEmployeeQueryAsync(scope, options);

		if (input.EmployeeId is Guid employeeId)
		{
			employeeQuery = ForEmployee(employeeQuery, employeeId);
		}
		if (input.EmployeeGroup.HasValue)
		{
			employeeQuery = employeeQuery.Where(x => x.EmployeeGroup == input.EmployeeGroup);
		}
		if (input.IsTeaching.HasValue)
		{
			employeeQuery = input.IsTeaching.Value
				? employeeQuery.Where(x => x.EmployeeGroup == EmployeeGroupType.Teaching)
				: employeeQuery.Where(x => x.EmployeeGroup != EmployeeGroupType.Teaching);
		}
		if (!string.IsNullOrWhiteSpace(input.Department))
		{
			var department = input.Department.Trim();
			employeeQuery = employeeQuery.Where(x => x.Department != null && x.Department.Contains(department));
		}
		if (input.RoleId.HasValue)
		{
			employeeQuery = employeeQuery.Where(x => x.RoleId == input.RoleId);
		}
		employeeQuery = await ApplySearchPrefilterAsync(employeeQuery, input.Search, startDate, endDate);

		return await asyncExecuter.ToListAsync(ProjectEmployees(employeeQuery));
	}

	internal static IQueryable<Employee> ForEmployee(IQueryable<Employee> employees, Guid employeeId) =>
		employees.Where(x => x.Id == employeeId);

	internal static IQueryable<EmployeeProjection> ProjectEmployees(IQueryable<Employee> employeeQuery) =>
		employeeQuery.Select(x => new EmployeeProjection
		{
			EmployeeId = x.Id,
			EmployeeName = ((x.FirstName ?? "") + " " + (x.LastName ?? "")).Trim(),
			EmployeeCode = x.EmployeeCode,
			MobileNo = x.MobileNo,
			Department = x.Department,
			EmployeeGroup = x.EmployeeGroup,
			GenderType = x.GenderType,
			RoleId = x.RoleId,
			DateOfJoining = x.DateOfJoining,
			CreationTime = x.CreationTime,
			EmployeeStatusType = x.EmployeeStatusType,
			StatusLastChangedAt = x.StatusLastChangedAt,
			StatusEffectiveDate = x.StatusEffectiveDate
		});

	private async Task<IQueryable<Employee>> ApplySearchPrefilterAsync(
		IQueryable<Employee> employeeQuery,
		string? search,
		DateOnly startDate,
		DateOnly endDate)
	{
		if (string.IsNullOrWhiteSpace(search))
		{
			return employeeQuery;
		}

		var trimmed = search.Trim().ToLowerInvariant();
		var attendanceQuery = await employeeAttendanceRepository.GetQueryableAsync();
		var remarkEmployeeIds = attendanceQuery
			.Where(x =>
				x.AttendanceDate >= startDate &&
				x.AttendanceDate <= endDate &&
				x.Remarks != null &&
				x.Remarks.ToLower().Contains(trimmed))
			.Select(x => x.EmployeeId);

		return employeeQuery.Where(x =>
			(((x.FirstName ?? "") + " " + (x.LastName ?? "")).ToLower().Contains(trimmed)) ||
			(x.EmployeeCode ?? "").ToLower().Contains(trimmed) ||
			(x.MobileNo ?? "").ToLower().Contains(trimmed) ||
			remarkEmployeeIds.Contains(x.Id));
	}

	private static bool ShouldRetryExplicitEmployeeWithoutAcademicYear(GetAttendanceRegisterInput input) =>
		input.EmployeeId.HasValue &&
		input.AcademicYearId.HasValue &&
		!input.EducationMediumStageId.HasValue && input.EducationMediumStageIds.Count == 0;
}