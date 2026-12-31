using ShikshaMitra.HR.WorkShifts;
using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Common;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.TenantSettings;
using ShikshaMitra.TenantSettings.AcademicYears;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.Data;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using H = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR;

namespace ShikshaMitra.HR.Setup;

[Authorize, RemoteService(false)]
public class HrSetupReadinessAppService(HrSchoolClock schoolClock,
	IPermissionChecker permissions, IIdentityUserRepository users, Lazy<IIdentityRoleRepository> roles,
	Lazy<IRepository<AcademicYear, Guid>> years, Lazy<IRepository<EmployeeWorkShift, Guid>> shifts,
	Lazy<HrSetupPolicyReadinessReader> policies, Lazy<HrSetupPayrollReadinessReader> payroll,
	IHrSetupReadinessStore store) : ApplicationService, IHrSetupReadinessAppService
{
	// Only an explicit setup check needs the configuration readers. The dashboard checks
	// the operator's current access and reads the saved result for the requested year.
	public async Task<HrSetupReadinessDto> GetAsync(Guid? academicYearId = null)
	{
		if (CurrentTenant.Id is not Guid tenantId || !await CanCheckAsync(tenantId))
			throw new AbpAuthorizationException();

		var school = await schoolClock.ReadAsync();
		var checkedAt = school.Instant.UtcDateTime;
		var revision = academicYearId.HasValue ? await store.ReadRevisionAsync() : Guid.Empty;
		var yearRows = await years.Value.GetListAsync(x => x.TenantId == tenantId);
		var year = academicYearId.HasValue ? yearRows.SingleOrDefault(x => x.Id == academicYearId.Value) : null;
		if (academicYearId.HasValue && year == null) throw new EntityNotFoundException(typeof(AcademicYear), academicYearId.Value);
		var result = new HrSetupReadinessDto
		{
			AcademicYearId = year?.Id,
			AvailableYears = yearRows.OrderByDescending(x => x.StartDate).Select(x => new HrSetupYearDto
			{ Id = x.Id, Name = x.Name, StartDate = x.StartDate, EndDate = x.EndDate }).ToList()
		};
		result.Checks.Add(new()
		{
			Code = "academic-year",
			Step = "policies",
			State = year == null ? "missing" : "ready",
			Reason = year != null ? "Academic year selected." : yearRows.Count == 0 ? "An administrator must create an academic year in Institute Setup." : "Select an academic year to check its policies.",
			CanConfigure = yearRows.Count > 0
		});
		var shiftRows = await shifts.Value.GetListAsync(x => x.TenantId == tenantId);
		var usableShift = shiftRows.Any(x => x.IsActive && !string.IsNullOrWhiteSpace(x.ShiftName) && x.EndTime > x.StartTime);
		result.Checks.Add(new()
		{
			Code = "shift",
			Step = "staff",
			State = usableShift ? "ready" : shiftRows.Count == 0 ? "missing" : "invalid",
			Reason = usableShift ? "A usable staff shift is available." : "Create a staff shift with valid start and end times.",
			CanConfigure = await permissions.IsGrantedAsync(H.AttendanceAndLeave_Setting_ShiftManagement.Add)
		});
		var employeeRoles = (await roles.Value.GetListAsync()).Where(x => x.TenantId == tenantId && EmployeeRoleEligibility.IsOnboardingAssignable(x)).ToList();
		foreach (var group in new[] { EmployeeGroupType.Teaching, EmployeeGroupType.NonTeaching })
		{
			var covered = employeeRoles.Any(x => EmployeeGroupAudience.IsAssignableTo(x.GetProperty<string>(EmployeeGroupAudience.ExtraPropertyName), group));
			var name = group == EmployeeGroupType.Teaching ? "Teaching" : "Non Teaching";
			result.Checks.Add(new()
			{
				Code = group == EmployeeGroupType.Teaching ? "teaching-role" : "non-teaching-role",
				Step = "staff",
				State = covered ? "ready" : "missing",
				Reason = covered ? $"An approved {name} employee role is available." : $"Approve an Employee-audience role for {name} onboarding in Role Management.",
				CanConfigure = await permissions.IsGrantedAsync(IdentityPermissions.Roles.Default) && await permissions.IsGrantedAsync(IdentityPermissions.Roles.Update)
			});
		}
		result.Checks.AddRange(await policies.Value.ReadAsync(year, tenantId));
		result.Checks.AddRange(await payroll.Value.ReadAsync(tenantId, school));
		result.IsReady = result.Checks.All(x => x.State == "ready");
		if (year != null)
			await store.RecordAsync(year.Id, revision, result.IsReady, checkedAt, TimeZoneInfo.ConvertTimeToUtc(school.Month.AddMonths(1), school.Zone));
		return result;
	}

	public async Task<bool?> GetSavedStatusAsync(Guid academicYearId)
	{
		if (CurrentTenant.Id is not Guid tenantId || !await CanCheckAsync(tenantId)) return null;
		return await store.ReadStatusAsync(academicYearId, DateTime.SpecifyKind(Clock.Now, DateTimeKind.Utc));
	}

	private async Task<bool> CanCheckAsync(Guid tenantId)
	{
		if (CurrentUser.Id is not Guid userId) return false;
		var actor = await users.FindAsync(userId, includeDetails: false);
		if (actor == null || actor.TenantId != tenantId || !actor.IsActive) return false;
		foreach (var action in HrSetupPermissions.Operators)
			if (await permissions.IsGrantedAsync(action)) return true;
		return false;
	}
}
