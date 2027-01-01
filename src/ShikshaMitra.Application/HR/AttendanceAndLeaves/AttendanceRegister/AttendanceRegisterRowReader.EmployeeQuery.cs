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
	private async Task<List<EmployeeProjection>> BuildFilteredEmployeesAsync(
		GetAttendanceRegisterInput input,
		DateOnly startDate,
		DateOnly endDate,
		UserScopeContext scope)
	{
		var employees = await LoadFilteredEmployeesAsync(input, startDate, endDate, scope, input.AcademicYearId);
		if (employees.Count == 0 && ShouldRetryExplicitEmployeeWithoutAcademicYear(input))
		{
			employees = await LoadFilteredEmployeesAsync(input, startDate, endDate, scope, academicYearId: null);
		}

		if (employees.Count == 0)
		{
			return employees;
		}

		var employeeIds = employees.Select(x => x.EmployeeId).ToList();
		// For school-wide summaries the year limits display stages, not the roster.
		// Keep the assignment order and apply the year when selecting display IDs.
		var summaryYear = input is GetGroupedAttendanceRegisterInput { IncludeDays: false, EducationMediumStageId: null }
			&& HrUserScopeAccess.HasHrWideAccess(scope) ? input.AcademicYearId : null;
		var stageLookup = await hrEmployeeScopeQueryService.BuildEmployeeStageLookupAsync(
			employeeIds, summaryYear.HasValue ? null : input.AcademicYearId);
		HashSet<Guid> displayStageIds;
		if (input.EducationMediumStageId is Guid requestedStage)
			displayStageIds = [requestedStage];
		else
		{
			var assignedIds = stageLookup.Values.SelectMany(stages => stages).Distinct().ToList();
			displayStageIds = summaryYear is Guid year
				? await Lookups.GetYearStageIdsAsync(assignedIds, year)
				: await hrEmployeeScopeQueryService.ResolveAccessibleDisplayStagesAsync(assignedIds, scope);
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

		return input.EducationMediumStageIds.Count == 0
			? employees
			: employees.Where(x => x.AssignedStageIds.Count > 0).ToList();
	}

	private async Task<List<EmployeeProjection>> LoadFilteredEmployeesAsync(
		GetAttendanceRegisterInput input,
		DateOnly startDate,
		DateOnly endDate,
		UserScopeContext scope,
		Guid? academicYearId)
	{
		var employeeQuery = await hrEmployeeScopeQueryService.BuildScopedEmployeeQueryAsync(
			scope,
			new HrEmployeeScopeOptions
			{
				AcademicYearId = academicYearId,
				EducationMediumStageId = input.EducationMediumStageId,
				ActiveOnOrAfter = startDate,
				JoinedOnOrBefore = endDate,
				TreatNullStatusAsActive = true,
				IncludeUnassignedEmployeesWhenAcademicYearScoped =
					academicYearId.HasValue && !input.EducationMediumStageId.HasValue
			});

		if (input.EmployeeId.HasValue)
		{
			employeeQuery = employeeQuery.Where(x => x.Id == input.EmployeeId);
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