using System;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Common;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.TenantSettings.AcademicSetups;
using ShikshaMitra.TenantSettings.AcademicSetups.EducationBoards;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.EducationMediums;
using Volo.Abp.Data;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.PermissionManagement;
using Volo.Abp.TenantManagement;
using Volo.Abp.Uow;
using Permissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR.TeacherPerformancePilot;

namespace ShikshaMitra.HR.ProfessionalManagement;

public partial class TeacherPerformancePilotApiFactory
{
	public record PilotStaff(Guid User, Guid Staff);
	public record PilotSchool(Guid Tenant, Guid Year, PilotStaff Teacher, PilotStaff Mentor, PilotStaff Successor, DateOnly Today);

	public async Task<Guid> CreateTenantAsync()
	{
		Guid tenantId = default;
		await InAsync(null, async services =>
		{
			var tenant = await services.GetRequiredService<TenantManager>().CreateAsync($"Pilot-{Guid.NewGuid():N}");
			await services.GetRequiredService<ITenantRepository>().InsertAsync(tenant, true);
			tenantId = tenant.Id;
		});
		return tenantId;
	}

	public async Task<PilotSchool> SeedAsync()
	{
		var tenantId = await CreateTenantAsync();
		Guid yearId = default;
		var today = DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromMinutes(330)).DateTime);
		PilotStaff teacher = null!, mentor = null!, successor = null!;
		await InAsync(tenantId, async services =>
		{
			var first = today.AddMonths(-4).ToDateTime(TimeOnly.MinValue);
			var last = today.AddMonths(4).ToDateTime(TimeOnly.MinValue);
			var year = await services.GetRequiredService<AcademicYearManager>().CreateAsync("Pilot year", first, last);
			await services.GetRequiredService<IRepository<AcademicYear, Guid>>().InsertAsync(year, true);
			yearId = year.Id;
			var board = await services.GetRequiredService<EducationBoardManager>().CreateAsync(yearId, EducationBoardType.CBSE, first, last);
			await services.GetRequiredService<IRepository<EducationBoard, Guid>>().InsertAsync(board, true);
			var medium = await services.GetRequiredService<EducationMediumManager>().CreateAsync(board.Id, "English");
			await services.GetRequiredService<IRepository<EducationMedium, Guid>>().InsertAsync(medium, true);
			var stage = await services.GetRequiredService<EducationMediumStageManager>().CreateAsync(medium.Id, "Secondary");
			await services.GetRequiredService<IRepository<EducationMediumStage, Guid>>().InsertAsync(stage, true);
			var role = new IdentityRole(Guid.NewGuid(), "Pilot staff", tenantId);
			role.SetProperty(EmployeeRoleAudience.ExtraPropertyName, EmployeeRoleAudience.Employee);
			role.SetProperty(EmployeeGroupAudience.ExtraPropertyName, EmployeeGroupAudience.Teaching);
			role.SetProperty(EmployeeOnboardingRoleAssignment.ExtraPropertyName, true);
			await services.GetRequiredService<IIdentityRoleRepository>().InsertAsync(role, true);
			teacher = await AddStaffAsync("Teacher", 1, services, tenantId, role.Id, stage.Id, today, Permissions.GrowthSelf, Permissions.CpdSelf);
			mentor = await AddStaffAsync("Mentor", 2, services, tenantId, role.Id, stage.Id, today, Permissions.ManageCohort, Permissions.GrowthMentor, Permissions.CpdVerify, Permissions.CpdWorksheetView);
			successor = await AddStaffAsync("Successor", 3, services, tenantId, role.Id, stage.Id, today, Permissions.GrowthMentor);
		});
		return new(tenantId, yearId, teacher, mentor, successor, today);
	}

	private static async Task<PilotStaff> AddStaffAsync(string name, int fixtureNumber, IServiceProvider services, Guid tenantId, Guid roleId, Guid stageId,
		DateOnly today, params string[] grants)
	{
		var user = new IdentityUser(Guid.NewGuid(), name, $"{name}@example.test", tenantId);
		await services.GetRequiredService<IIdentityUserRepository>().InsertAsync(user, true);
		var employee = await services.GetRequiredService<EmployeeManager>().CreateEmployeeAsync(user.Id, roleId, name, "Fixture", null,
			name, EmployeeStatusType.Active, today.AddYears(-30), email: user.Email, panNo: $"ABCDE{fixtureNumber:0000}F",
			adharNo: $"00000000{fixtureNumber:0000}", dateOfJoining: today.AddYears(-1), employeeGroup: EmployeeGroupType.Teaching);
		await services.GetRequiredService<IEmployeeRepository>().InsertAsync(employee, true);
		await services.GetRequiredService<IRepository<EmployeeOrganizationAssignment, Guid>>()
			.InsertAsync(new EmployeeOrganizationAssignment(Guid.NewGuid(), tenantId, employee.Id, stageId), true);
		await services.GetRequiredService<IRepository<UserScopeAssignment, Guid>>()
			.InsertAsync(new UserScopeAssignment(Guid.NewGuid(), tenantId, userId: user.Id, description: "Synthetic teacher pilot"), true);
		var permissionGrants = services.GetRequiredService<IPermissionGrantRepository>();
		foreach (var grant in grants)
			await permissionGrants.InsertAsync(new PermissionGrant(Guid.NewGuid(), grant, "U", user.Id.ToString(), tenantId), true);
		return new(user.Id, employee.Id);
	}

	public async Task InAsync(Guid? tenantId, Func<IServiceProvider, Task> action)
	{
		using var scope = Services.CreateScope();
		using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenantId);
		using var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: true);
		await action(scope.ServiceProvider);
		await unit.CompleteAsync();
	}
}
