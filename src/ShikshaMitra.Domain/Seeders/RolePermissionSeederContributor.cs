using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Constants.Permissions;
using Volo.Abp.Data;
using Volo.Abp.Guids;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.TenantManagement;
using Volo.Abp.Uow;

namespace ShikshaMitra.Seeders;

public class RolePermissionSeederContributor : BaseSeederContributor
{
	internal const string StepName = "RolePermissionSeeder";
	// Compatibility step only. Defaults belong to the new-role creation transaction.
	internal const string StepVersion = "RolePermissionSeeder:v25";
	internal const int StepOrder = 120;

	public RolePermissionSeederContributor(
		ICurrentTenant currentTenant,
		IGuidGenerator guidGenerator,
		IUnitOfWork unitOfWork,
		IIdentityRoleRepository roleRepository,
		IPermissionGrantSeedRepository permissionGrantSeedRepository)
		: base(currentTenant, guidGenerator, unitOfWork)
	{
	}

	public override Task SeedAsync(DataSeedContext context) => Task.CompletedTask;

	internal static string[] GetInitialPermissions(string roleName, Guid? tenantId)
	{
		var permissions = BuildRolePermissions().GetValueOrDefault(roleName) ?? [];
		if (tenantId != null || !IsHostAdministratorRole(roleName))
		{
			return permissions
				.Distinct(StringComparer.OrdinalIgnoreCase)
				.ToArray();
		}

		return permissions
			.Concat(HostPlatformPermissions())
			.Distinct(StringComparer.OrdinalIgnoreCase)
			.ToArray();
	}

	private static bool IsHostAdministratorRole(string roleName) =>
		roleName.Equals("admin", StringComparison.OrdinalIgnoreCase) ||
		roleName.Equals("super-admin", StringComparison.OrdinalIgnoreCase);

	internal static Dictionary<string, string[]> BuildRolePermissions()
	{
		var tenantAdminPermissions = TenantAdminPermissions();
		var applicationPermissions = AllApplicationPermissions();
		var leaveSelfServicePermissions = LeaveSelfServicePermissions();
		var academicStaffPermissions = ModulePermissions(
			ShikshaMitraModulePermissions.Dashboard,
			ShikshaMitraModulePermissions.Students,
			ShikshaMitraModulePermissions.Academics,
			ShikshaMitraModulePermissions.ClassManagement,
			ShikshaMitraModulePermissions.Calendar)
			.Concat(leaveSelfServicePermissions)
			.ToArray();
		var officeStaffPermissions = ModulePermissions(
			ShikshaMitraModulePermissions.Dashboard,
			ShikshaMitraModulePermissions.Students,
			ShikshaMitraModulePermissions.Communication,
			ShikshaMitraModulePermissions.Calendar,
			ShikshaMitraModulePermissions.InstituteSetup)
			.Concat(leaveSelfServicePermissions)
			.ToArray();
		var financeStaffPermissions = ModulePermissions(
			ShikshaMitraModulePermissions.Dashboard,
			ShikshaMitraModulePermissions.Students,
			ShikshaMitraModulePermissions.Finance)
			.Concat(leaveSelfServicePermissions)
			.ToArray();
		var hrStaffPermissions = ModulePermissions(
			ShikshaMitraModulePermissions.Dashboard,
			ShikshaMitraModulePermissions.HR,
			ShikshaMitraModulePermissions.Communication,
			ShikshaMitraModulePermissions.Calendar,
			ShikshaMitraModulePermissions.InstituteSetup)
			.Where(name => name != ShikshaMitraSubmodulePermissions.HR.PayrollManagement_SettingsStatutorySchemes.ConfigureCalculation).ToArray();
		var studentFamilyPermissions = ModulePermissions(
			ShikshaMitraModulePermissions.Dashboard,
			ShikshaMitraModulePermissions.Students,
			ShikshaMitraModulePermissions.Calendar);
		var admissionsReceptionistPermissions = AdmissionsBasePermissions()
			.Concat([
				ShikshaMitraSubmodulePermissions.Students.AdmissionApplications.Start,
				ShikshaMitraSubmodulePermissions.Students.AdmissionApplications.Edit,
				ShikshaMitraSubmodulePermissions.Students.AdmissionApplications.Submit,
				ShikshaMitraSubmodulePermissions.Students.StudentOnboarding.Edit
			]).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
		var admissionsCounselorPermissions = admissionsReceptionistPermissions
			.Concat([
				ShikshaMitraSubmodulePermissions.Students.AdmissionApplications.Advance,
				ShikshaMitraSubmodulePermissions.Students.AdmissionApplications.SkipStage,
				ShikshaMitraSubmodulePermissions.Students.AdmissionApplications.Decide,
				ShikshaMitraSubmodulePermissions.Students.StudentOnboarding.Waive,
				ShikshaMitraSubmodulePermissions.Students.StudentOnboarding.AllocateSeat,
				ShikshaMitraSubmodulePermissions.Students.StudentOnboarding.AllocateIdentifier
			]).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
		var admissionsApproverPermissions = admissionsCounselorPermissions
			.Concat([
				ShikshaMitraSubmodulePermissions.Students.AdmissionApplications.OverrideWorkflow,
				ShikshaMitraSubmodulePermissions.Students.AdmissionApplications.Offer,
				ShikshaMitraSubmodulePermissions.Students.AdmissionApplications.Finalize,
				ShikshaMitraSubmodulePermissions.Students.StudentOnboarding.Activate,
				ShikshaMitraSubmodulePermissions.Students.StudentOnboarding.Cancel,
				ShikshaMitraSubmodulePermissions.Students.StudentOnboarding.Repair
			]).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
		// Defaults apply only while creating a new built-in role, never to existing grants.
		var defaults = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
		{
			["admin"] = tenantAdminPermissions,
			["super-admin"] = tenantAdminPermissions,
			["Director"] = tenantAdminPermissions,
			["Principal"] = applicationPermissions,
			["Vice Principal"] = applicationPermissions,
			["Administrative Manager"] = applicationPermissions,
			["IT Administrator"] = applicationPermissions,
			["HOD"] = academicStaffPermissions.Where(permission =>
				permission != ShikshaMitraSubmodulePermissions.Academics.Examination_RecordMarks.Publish &&
				permission != ShikshaMitraSubmodulePermissions.Academics.Examination_RecordMarks.Unlock).ToArray(),
			["Teacher"] = academicStaffPermissions.Where(permission =>
				permission != ShikshaMitraSubmodulePermissions.Academics.Examination_RecordMarks.Verify &&
				permission != ShikshaMitraSubmodulePermissions.Academics.Examination_RecordMarks.Publish &&
				permission != ShikshaMitraSubmodulePermissions.Academics.Examination_RecordMarks.Unlock).ToArray(),
			["Clerk"] = officeStaffPermissions,
			["Office Assistant"] = officeStaffPermissions,
			["Finance Officer"] = financeStaffPermissions,
			["HR Manager"] = hrStaffPermissions.Concat(HrStaffPlatformPermissions()).ToArray(),
			["Admissions Receptionist"] = admissionsReceptionistPermissions,
			["Admissions Counselor"] = admissionsCounselorPermissions,
			["Admissions Approver"] = admissionsApproverPermissions,
			["Student"] = studentFamilyPermissions,
			["Parent"] = studentFamilyPermissions
		};
		var configure = ShikshaMitraSubmodulePermissions.HR.PayrollManagement_SettingsStatutorySchemes.ConfigureCalculation;
		return defaults.ToDictionary(x => x.Key, x => x.Key is "admin" or "super-admin"
			? x.Value : x.Value.Where(permission => permission != configure).ToArray(), StringComparer.OrdinalIgnoreCase);
	}

	private static string[] AdmissionsBasePermissions() =>
	[
		ShikshaMitraModulePermissions.Students,
		ShikshaMitraSubModulePermissions.Enrollment,
		ShikshaMitraSubModulePermissions.StudentOnboarding,
		ShikshaMitraSubmodulePermissions.Students.Default,
		ShikshaMitraSubmodulePermissions.Students.Admissions.View,
		ShikshaMitraSubmodulePermissions.Students.AdmissionInquiries.View,
		ShikshaMitraSubmodulePermissions.Students.AdmissionInquiries.Manage,
		ShikshaMitraSubmodulePermissions.Students.AdmissionInquiries.Create,
		ShikshaMitraSubmodulePermissions.Students.AdmissionInquiries.Edit,
		ShikshaMitraSubmodulePermissions.Students.AdmissionInquiries.Assign,
		ShikshaMitraSubmodulePermissions.Students.AdmissionApplicants.View,
		ShikshaMitraSubmodulePermissions.Students.AdmissionApplicants.Edit,
		ShikshaMitraSubmodulePermissions.Students.AdmissionApplicants.NotesView,
		ShikshaMitraSubmodulePermissions.Students.AdmissionApplicants.NotesCreate,
		ShikshaMitraSubmodulePermissions.Students.AdmissionApplications.View,
		ShikshaMitraSubmodulePermissions.Students.AdmissionWorkflows.View,
		ShikshaMitraSubmodulePermissions.Students.AdmissionForms.View,
		ShikshaMitraSubmodulePermissions.Students.StudentOnboarding.View
	];

	private static string[] LeaveSelfServicePermissions() =>
	[
		ShikshaMitraModulePermissions.HR,
		ShikshaMitraSubModulePermissions.LeaveManagement,
		ShikshaMitraSubmodulePermissions.HR.Default,
		ShikshaMitraSubmodulePermissions.HR.LeaveManagement_LeaveCenter.View,
		ShikshaMitraSubmodulePermissions.HR.LeaveManagement_LeaveCenter.Add,
		ShikshaMitraSubmodulePermissions.HR.LeaveManagement_LeaveCenter.Delete
	];

	private static string[] ModulePermissions(params string[] modulePermissions)
	{
		var detailedModuleKeys = modulePermissions
			.Select(ToDetailedModuleKey)
			.Where(key => key != null)
			.Cast<string>()
			.ToHashSet(StringComparer.OrdinalIgnoreCase);

		return modulePermissions
			.Concat(ShikshaMitraSubModulePermissions.All
				.Where(permission => BelongsToAnyModule(permission, modulePermissions)))
			.Concat(ShikshaMitraSubmodulePermissions.AllModules
				.Where(module => detailedModuleKeys.Contains(module.Key))
				.Select(module => module.Key))
			.Concat(ShikshaMitraSubmodulePermissions.AllModules
				.Where(module => detailedModuleKeys.Contains(module.Key))
				.SelectMany(module => module.Value.Submodules.Values)
				.SelectMany(submodule => submodule.Permissions))
			.Distinct(StringComparer.OrdinalIgnoreCase)
			.ToArray();
	}

	private static string? ToDetailedModuleKey(string modulePermission)
	{
		var prefix = $"{ShikshaMitraModulePermissions.GroupName}.";
		return modulePermission.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
			? modulePermission[prefix.Length..]
			: null;
	}

	private static bool BelongsToAnyModule(string permission, IEnumerable<string> modulePermissions) =>
		modulePermissions.Any(modulePermission =>
			permission.StartsWith($"{modulePermission}.", StringComparison.OrdinalIgnoreCase));

	private static string[] AllApplicationPermissions() =>
			AllModulePermissions()
			.Concat(AllDetailedModulePermissions())
			.Concat(AllClassicSubModulePermissions())
			.Concat(AllDetailedSubmodulePermissions())
			.Concat(AllPlatformPermissions())
			.Distinct(StringComparer.OrdinalIgnoreCase)
			.ToArray();

	private static string[] TenantAdminPermissions() =>
		AllApplicationPermissions()
			.Concat(TenantAdminPermissionRepairs())
			.Concat(TenantAdminPlatformPermissions())
			.Distinct(StringComparer.OrdinalIgnoreCase)
			.ToArray();

	private static IEnumerable<string> AllModulePermissions() =>
		ShikshaMitraModulePermissions.All;

	private static IEnumerable<string> AllDetailedModulePermissions() =>
		ShikshaMitraSubmodulePermissions.AllModules.Keys;

	private static IEnumerable<string> AllClassicSubModulePermissions() =>
		ShikshaMitraSubModulePermissions.All;

	private static IEnumerable<string> AllDetailedSubmodulePermissions() =>
		ShikshaMitraSubmodulePermissions.AllModules
			.SelectMany(module => module.Value.Submodules.Values)
			.SelectMany(submodule => submodule.Permissions);

	private static IEnumerable<string> TenantAdminPermissionRepairs()
	{
		yield return ShikshaMitraSubmodulePermissions.HR.AttendanceAndLeave_AttendanceTracking.View;
		yield return ShikshaMitraSubmodulePermissions.HR.AttendanceAndLeave_AttendanceTracking.Add;

		foreach (var permission in ShikshaMitraSubmodulePermissions.Finance.Fees_Adjustment.All)
		{
			yield return permission;
		}
	}

	private static IEnumerable<string> AllPlatformPermissions()
	{
		yield return "ShikshaMitra.Group";
		yield return "ShikshaMitra.Group.List";
		yield return "ShikshaMitra.Group.View";
		yield return "ShikshaMitra.Group.Add";
		yield return "ShikshaMitra.Group.Create";
		yield return "ShikshaMitra.Group.Edit";
		yield return "ShikshaMitra.Group.Delete";
		yield return TenantManagementPermissions.Tenants.Default;
	}

	private static IEnumerable<string> TenantAdminPlatformPermissions()
	{
		yield return "ShikshaMitra.UserScope";
		yield return "ShikshaMitra.UserScope.Assign";
		yield return "ShikshaMitra.UserScope.Revoke";
		yield return "ShikshaMitra.UserScope.View";
		yield return "ShikshaMitra.UserScope.BulkAssign";
		yield return "ShikshaMitra.UserScope.Manage";
		yield return "AbpPermissionManagement.Permissions";
		yield return "AbpPermissionManagement.Permissions.Manage";
		yield return TenantManagementPermissions.Tenants.Update;
		yield return IdentityPermissions.Users.Default;
		yield return "AbpIdentity.Users.Add";
		yield return "AbpIdentity.Users.Create";
		yield return "AbpIdentity.Users.View";
		yield return IdentityPermissions.Users.ManagePermissions;
		yield return IdentityPermissions.Roles.Default;
		yield return "AbpIdentity.Roles.Add";
		yield return "AbpIdentity.Roles.Create";
		yield return "AbpIdentity.Roles.View";
		yield return IdentityPermissions.Roles.ManagePermissions;

		// New Attendance & Leave Submodule Permissions
		yield return "HR.AttendanceAndLeave.Dashboard.Add";
		yield return "HR.AttendanceAndLeave.Dashboard.Delete";
		yield return "HR.AttendanceAndLeave.AttendanceTracking.Delete";
		yield return "HR.AttendanceAndLeave.Setting.ShiftManagement.View";
		yield return "HR.AttendanceAndLeave.Setting.ShiftManagement.Add";
		yield return "HR.AttendanceAndLeave.Setting.ShiftManagement.Delete";

		// New Performance Management Submodule Permissions
		yield return "HR.PerformanceManagement.Overview.View";
		yield return "HR.PerformanceManagement.Overview.Add";
		yield return "HR.PerformanceManagement.Overview.Delete";
		yield return "HR.PerformanceManagement.Outcomes.View";
		yield return "HR.PerformanceManagement.Outcomes.Add";
		yield return "HR.PerformanceManagement.Outcomes.Delete";
		yield return "HR.PerformanceManagement.Reports.View";
		yield return "HR.PerformanceManagement.Reports.Add";
		yield return "HR.PerformanceManagement.Reports.Delete";
		yield return "HR.PerformanceManagement.Settings.Setup.View";
		yield return "HR.PerformanceManagement.Settings.Setup.Add";
		yield return "HR.PerformanceManagement.Settings.Setup.Delete";
		yield return "HR.PerformanceManagement.ReviewEmployees.View";
		yield return "HR.PerformanceManagement.ReviewEmployees.Add";
		yield return "HR.PerformanceManagement.ReviewEmployees.Delete";
		yield return "HR.PerformanceManagement.ManageCycles.View";
		yield return "HR.PerformanceManagement.ManageCycles.Add";
		yield return "HR.PerformanceManagement.ManageCycles.Delete";

		// Module Visibility Permission
		yield return "ShikshaMitra.Module.HR.PerformanceManagement.Settings";
	}

	private static IEnumerable<string> HrStaffPlatformPermissions()
	{
		yield return "ShikshaMitra.UserScope";
		yield return "ShikshaMitra.UserScope.Assign";
		yield return "ShikshaMitra.UserScope.Revoke";
		yield return "ShikshaMitra.UserScope.View";
		yield return "ShikshaMitra.UserScope.BulkAssign";
		yield return IdentityPermissions.Roles.Default;
		yield return "AbpIdentity.Roles.Add";
		yield return "AbpIdentity.Roles.Create";
		yield return "AbpIdentity.Roles.View";
	}

	private static IEnumerable<string> HostPlatformPermissions()
	{
		yield return HostTenants.HostTenantConsts.ManageStatusPermission;
		yield return TenantManagementPermissions.Tenants.Create;
		yield return "AbpTenantManagement.Tenants.Add";
		yield return TenantManagementPermissions.Tenants.Delete;
		yield return TenantManagementPermissions.Tenants.ManageConnectionStrings;
	}

}
