using Microsoft.AspNetCore.Identity;
using ShikshaMitra.Common;
using ShikshaMitra.Groups;
using ShikshaMitra.HR.Calendar.Holidays;
using ShikshaMitra.HR.Calendar.HolidayTypes;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Employees.Settings;
using ShikshaMitra.HR.Employees.Payroll;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.Settings;
using ShikshaMitra.HR.ProfessionalManagement;
using ShikshaMitra.TenantSettings;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.TenantSettings.AcademicSetups.EducationMediums;
using ShikshaMitra.TenantSettings.EducationBoards;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Volo.Abp;
using Volo.Abp.Data;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Guids;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Timing;
using Volo.Abp.Uow;

namespace ShikshaMitra.Seeders;

public partial class HRSeederContributor
{
	private async Task EnsureEmployeeOrganizationAssignmentsBatchAsync(
		IReadOnlyDictionary<string, Employee> employeesByEmail,
		IReadOnlyDictionary<string, SuratSeedEmployeeProfile> profilesByEmail)
	{
		var stages = (await _educationMediumStageRepository.GetQueryableAsync())
			.OrderBy(x => x.Name)
			.Select(x => new SeededEmployeeAcademicScopePolicy.Stage(
				x.Id,
				x.Name,
				x.EducationMedium.EducationBoard.Type))
			.ToList();
		if (stages.Count == 0 || employeesByEmail.Count == 0)
		{
			return;
		}

		var employeeIds = employeesByEmail.Values.Select(x => x.Id).ToHashSet();
		var existing = (await _employeeOrganizationAssignmentRepository.GetQueryableAsync())
			.Where(x => employeeIds.Contains(x.EmployeeId))
			.Select(x => new { x.EmployeeId, x.EducationMediumStageId }).ToList();
		var existingKeys = existing.Select(x => (x.EmployeeId, x.EducationMediumStageId)).ToHashSet();
		var assignments = new List<EmployeeOrganizationAssignment>();

		foreach (var (email, employee) in employeesByEmail)
		{
			if (!profilesByEmail.TryGetValue(email, out var profile))
			{
				continue;
			}

			foreach (var stageId in SeededEmployeeAcademicScopePolicy.ResolveStageIds(profile.RoleName, profile.Email, stages))
			{
				if (!existingKeys.Add((employee.Id, stageId)))
				{
					continue;
				}

				assignments.Add(new EmployeeOrganizationAssignment(
					GuidGenerator.Create(),
					CurrentTenant.Id,
					employee.Id,
					stageId));
			}
		}

		if (assignments.Count > 0)
		{
			await _employeeOrganizationAssignmentRepository.InsertManyAsync(assignments, autoSave: true);
		}

		await EnsureEmployeeAcademicStagePermissionsAsync(employeesByEmail.Values);

		_logger.LogInformation(
			"[HRSeeder] Employee organization assignments inserted={InsertedCount}",
			assignments.Count);
	}

	private async Task EnsureEmployeeAcademicStagePermissionsAsync(IEnumerable<Employee> employees)
	{
		var employeesWithUsers = employees
			.Where(x => x.UserId.HasValue)
			.ToList();
		if (employeesWithUsers.Count == 0)
		{
			return;
		}

		var employeeIds = employeesWithUsers.Select(x => x.Id).ToHashSet();
		var userIdByEmployeeId = employeesWithUsers.ToDictionary(x => x.Id, x => x.UserId!.Value);
		var assignments = (await _employeeOrganizationAssignmentRepository.GetQueryableAsync())
			.Where(x => employeeIds.Contains(x.EmployeeId))
			.Select(x => new { x.EmployeeId, x.EducationMediumStageId }).ToList();
		if (assignments.Count == 0)
		{
			return;
		}

		var userIds = userIdByEmployeeId.Values.ToHashSet();
		var existingPermissions = (await _educationMediumStagePermissionRepository.GetQueryableAsync())
			.Where(x => x.UserId.HasValue && userIds.Contains(x.UserId.Value))
			.Select(x => new { x.UserId, x.EducationMediumStageId }).ToList();
		var existingKeys = existingPermissions
			.Select(x => (x.UserId!.Value, x.EducationMediumStageId))
			.ToHashSet();

		var permissionsToInsert = new List<EducationMediumStagePermission>();
		foreach (var assignment in assignments)
		{
			if (!userIdByEmployeeId.TryGetValue(assignment.EmployeeId, out var userId))
			{
				continue;
			}

			if (!existingKeys.Add((userId, assignment.EducationMediumStageId)))
			{
				continue;
			}

			permissionsToInsert.AddRange(_academicSetupPermissionManager.CreateEducationMediumStagePermissions(
				userId,
				[assignment.EducationMediumStageId]));
		}

		if (permissionsToInsert.Count > 0)
		{
			await _educationMediumStagePermissionRepository.InsertManyAsync(permissionsToInsert, autoSave: true);
		}
	}
}
