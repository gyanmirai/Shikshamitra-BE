using System.Collections.Generic;

namespace ShikshaMitra.Constants.Permissions;

/// <summary>
/// HR module permissions and submodules
/// </summary>
public static partial class ShikshaMitraSubmodulePermissions
{
	/// <summary>
	/// HR module permissions
	/// </summary>
	public static partial class HR
	{
		/// <summary>
		/// Permission group name for HR module
		/// </summary>
		public const string GroupName = "HR";

		/// <summary>
		/// Display name for HR module permission group
		/// </summary>
		public const string GroupDisplayName = "Permission:HRModule";

		private const string ModuleName = GroupName;
		private const string DisplayName = $"{DisplayNamePrefix}:{GroupName}";

		public const string Default = ModuleName;

		public static readonly Dictionary<string, string> DisplayNames = new()
		{
			{ Default, DisplayName }
		};

		// Dashboard
		public static class Dashboard
		{
			private const string SubmoduleName = $"{ModuleName}.Dashboard";
			private const string SubmoduleDisplayName = $"{DisplayName}.Dashboard";

			public const string View = $"{SubmoduleName}.View";

			public static readonly string[] All = { View };
			public static readonly Dictionary<string, string> DisplayNames = new()
			{
				{ SubmoduleName, SubmoduleDisplayName },
				{ View, $"{SubmoduleDisplayName}.View" }
			};
		}

		// Reports
		public static class Reports
		{
			private const string SubmoduleName = $"{ModuleName}.Reports";
			private const string SubmoduleDisplayName = $"{DisplayName}.Reports";

			public const string View = $"{SubmoduleName}.View";
			public const string Build = $"{SubmoduleName}.Build";
			public const string Export = $"{SubmoduleName}.Export";
			public const string Schedule = $"{SubmoduleName}.Schedule";
			public const string ManageTemplates = $"{SubmoduleName}.ManageTemplates";
			public const string Delete = $"{SubmoduleName}.Delete";
			public const string Share = $"{SubmoduleName}.Share";
			public const string Add = Build;

			public static readonly string[] All = { View, Build, Export, Schedule, ManageTemplates, Delete, Share };
			public static readonly Dictionary<string, string> DisplayNames = new()
			{
				{ SubmoduleName, SubmoduleDisplayName },
				{ View, $"{SubmoduleDisplayName}.View" },
				{ Build, $"{SubmoduleDisplayName}.Build" },
				{ Export, $"{SubmoduleDisplayName}.Export" },
				{ Schedule, $"{SubmoduleDisplayName}.Schedule" },
				{ ManageTemplates, $"{SubmoduleDisplayName}.ManageTemplates" },
				{ Delete, $"{SubmoduleDisplayName}.Delete" },
				{ Share, $"{SubmoduleDisplayName}.Share" }
			};
		}

		public static class Calendar
		{
			private const string SubmoduleName = $"{ModuleName}.Calendar";
			private const string SubmoduleDisplayName = $"{DisplayName}.Calendar";

			public const string View = $"{SubmoduleName}.View";
			public const string Add = $"{SubmoduleName}.Add";
			public const string Delete = $"{SubmoduleName}.Delete";

			public static readonly string[] All = { View, Add, Delete };
			public static readonly Dictionary<string, string> DisplayNames = new()
			{
				{ SubmoduleName, SubmoduleDisplayName },
				{ View, $"{SubmoduleDisplayName}.View" },
				{ Add, $"{SubmoduleDisplayName}.Add" },
				{ Delete, $"{SubmoduleDisplayName}.Delete" }
			};
		}

		public static class Policies
		{
			private const string SubmoduleName = $"{ModuleName}.Policies";
			private const string SubmoduleDisplayName = $"{DisplayName}.Policies";
			private const string LegacyCreateName = $"{SubmoduleName}.Create";

			public const string View = $"{SubmoduleName}.View";
			public const string Add = $"{SubmoduleName}.Add";
			[System.Obsolete("Use Add instead")]
			public const string Create = LegacyCreateName;
			public const string Edit = $"{SubmoduleName}.Edit";
			public const string Archive = $"{SubmoduleName}.Archive";
			public const string SetDefault = $"{SubmoduleName}.SetDefault";
			public const string Assign = $"{SubmoduleName}.Assign";
			public const string Clone = $"{SubmoduleName}.Clone";
			public const string PreviewImpact = $"{SubmoduleName}.PreviewImpact";
			public const string ViewAudit = $"{SubmoduleName}.ViewAudit";

			public static readonly string[] All =
			{
				View, Add, LegacyCreateName, Edit, Archive, SetDefault, Assign, Clone, PreviewImpact, ViewAudit
			};

			public static readonly Dictionary<string, string> DisplayNames = new()
			{
				{ SubmoduleName, SubmoduleDisplayName },
				{ View, $"{SubmoduleDisplayName}.View" },
				{ Add, $"{SubmoduleDisplayName}.Add" },
				{ LegacyCreateName, $"{SubmoduleDisplayName}.Create" },
				{ Edit, $"{SubmoduleDisplayName}.Edit" },
				{ Archive, $"{SubmoduleDisplayName}.Archive" },
				{ SetDefault, $"{SubmoduleDisplayName}.SetDefault" },
				{ Assign, $"{SubmoduleDisplayName}.Assign" },
				{ Clone, $"{SubmoduleDisplayName}.Clone" },
				{ PreviewImpact, $"{SubmoduleDisplayName}.PreviewImpact" },
				{ ViewAudit, $"{SubmoduleDisplayName}.ViewAudit" }
			};
		}

		// Notification
		public static class Notification
		{
			private const string SubmoduleName = $"{ModuleName}.Notification";
			private const string SubmoduleDisplayName = $"{DisplayName}.Notification";

			public const string View = $"{SubmoduleName}.View";
			public const string Add = $"{SubmoduleName}.Add";
			public const string Delete = $"{SubmoduleName}.Delete";

			public static readonly string[] All = { View, Add, Delete };
			public static readonly Dictionary<string, string> DisplayNames = new()
			{
				{ SubmoduleName, SubmoduleDisplayName },
				{ View, $"{SubmoduleDisplayName}.View" },
				{ Add, $"{SubmoduleDisplayName}.Add" },
				{ Delete, $"{SubmoduleDisplayName}.Delete" }
			};
		}

		public static readonly Dictionary<string, SubmoduleInfo> Submodules = new()
		{
			{ "HR.Dashboard", new SubmoduleInfo(Dashboard.All, Dashboard.DisplayNames) },
			{ "HR.Policies", new SubmoduleInfo(Policies.All, Policies.DisplayNames) },
			{ "HR.Policies.Calendars", new SubmoduleInfo(Policies_Calendars.All, Policies_Calendars.DisplayNames) },
			{ "HR.Policies.Payroll", new SubmoduleInfo(Policies_Payroll.All, Policies_Payroll.DisplayNames) },
			{ "HR.Policies.Attendance", new SubmoduleInfo(Policies_Attendance.All, Policies_Attendance.DisplayNames) },
			{ "HR.Policies.PolicyAssignment", new SubmoduleInfo(Policies_PolicyAssignment.All, Policies_PolicyAssignment.DisplayNames) },
			{ "HR.Policies.PolicyImpact", new SubmoduleInfo(Policies_PolicyImpact.All, Policies_PolicyImpact.DisplayNames) },
			{ "HR.Calendar", new SubmoduleInfo(Calendar.All, Calendar.DisplayNames) },
			{ "HR.Employee.EmployeeList", new SubmoduleInfo(Employee_EmployeeList.All, Employee_EmployeeList.DisplayNames) },
			{ "HR.Employee.EmployeeOnboarding", new SubmoduleInfo(Employee_EmployeeOnboarding.All, Employee_EmployeeOnboarding.DisplayNames) },
			{ "HR.Employee.ICard", new SubmoduleInfo(Employee_ICard.All, Employee_ICard.DisplayNames) },
			{ "HR.Employee.Setting.DocumentTypes", new SubmoduleInfo(Employee_SettingDocumentTypes.All, Employee_SettingDocumentTypes.DisplayNames) },
			{ "HR.PayrollManagement", new SubmoduleInfo(PayrollManagement.All, PayrollManagement.DisplayNames) },
			{ "HR.PayrollManagement.Overview", new SubmoduleInfo(PayrollManagement_Overview.All, PayrollManagement_Overview.DisplayNames) },
			{ "HR.PayrollManagement.Dashboard", new SubmoduleInfo(PayrollManagement_Dashboard.All, PayrollManagement_Dashboard.DisplayNames) },
			{ "HR.PayrollManagement.RunPayroll", new SubmoduleInfo(PayrollManagement_RunPayroll.All, PayrollManagement_RunPayroll.DisplayNames) },
			{ "HR.PayrollManagement.GenerateSalarySlip", new SubmoduleInfo(PayrollManagement_GenerateSalarySlip.All, PayrollManagement_GenerateSalarySlip.DisplayNames) },
			{ "HR.PayrollManagement.PayrollStructure", new SubmoduleInfo(PayrollManagement_PayrollStructure.All, PayrollManagement_PayrollStructure.DisplayNames) },
			{ "HR.PayrollManagement.CompensationRevisions", new SubmoduleInfo(PayrollManagement_CompensationRevisions.All, PayrollManagement_CompensationRevisions.DisplayNames) },
			{ "HR.PayrollManagement.Settings.EarningComponents", new SubmoduleInfo(PayrollManagement_SettingsEarningComponents.All, PayrollManagement_SettingsEarningComponents.DisplayNames) },
			{ "HR.PayrollManagement.Settings.DeductionComponents", new SubmoduleInfo(PayrollManagement_SettingsDeductionComponents.All, PayrollManagement_SettingsDeductionComponents.DisplayNames) },
			{ "HR.PayrollManagement.Settings.PfRule", new SubmoduleInfo(PayrollManagement_SettingsPfRule.All, PayrollManagement_SettingsPfRule.DisplayNames) },
			{ "HR.PayrollManagement.Settings.PayrollPolicies", new SubmoduleInfo(PayrollManagement_SettingsPayrollPolicies.All, PayrollManagement_SettingsPayrollPolicies.DisplayNames) },
			{ "HR.PayrollManagement.Settings.SalaryTemplates", new SubmoduleInfo(PayrollManagement_SettingsSalaryTemplates.All, PayrollManagement_SettingsSalaryTemplates.DisplayNames) },
			{ "HR.PayrollManagement.Settings.StatutorySchemes", new SubmoduleInfo(PayrollManagement_SettingsStatutorySchemes.All, PayrollManagement_SettingsStatutorySchemes.DisplayNames) },
			{ "HR.PayrollManagement.Settings.Tds", new SubmoduleInfo(PayrollManagement_SettingsTds.All, PayrollManagement_SettingsTds.DisplayNames) },
			{ "HR.PayrollManagement.Settings.ProfessionalTax", new SubmoduleInfo(PayrollManagement_SettingsProfessionalTax.All, PayrollManagement_SettingsProfessionalTax.DisplayNames) },
			{ "HR.AttendanceAndLeave.Dashboard", new SubmoduleInfo(AttendanceAndLeave_Dashboard.All, AttendanceAndLeave_Dashboard.DisplayNames) },
			{ "HR.AttendanceAndLeave.MarkAttendance", new SubmoduleInfo(AttendanceAndLeave_MarkAttendance.All, AttendanceAndLeave_MarkAttendance.DisplayNames) },
			{ "HR.AttendanceAndLeave.BiometricAttendance", new SubmoduleInfo(AttendanceAndLeave_BiometricAttendance.All, AttendanceAndLeave_BiometricAttendance.DisplayNames) },
			{ "HR.AttendanceAndLeave.AttendanceTracking", new SubmoduleInfo(AttendanceAndLeave_AttendanceTracking.All, AttendanceAndLeave_AttendanceTracking.DisplayNames) },
			{ "HR.AttendanceAndLeave.Evaluations", new SubmoduleInfo(AttendanceAndLeave_Evaluations.All, AttendanceAndLeave_Evaluations.DisplayNames) },
			{ "HR.AttendanceAndLeave.Setting.ShiftManagement", new SubmoduleInfo(AttendanceAndLeave_Setting_ShiftManagement.All, AttendanceAndLeave_Setting_ShiftManagement.DisplayNames) },
			{ "HR.LeaveManagement.LeaveCenter", new SubmoduleInfo(LeaveManagement_LeaveCenter.All, LeaveManagement_LeaveCenter.DisplayNames) },
			{ "HR.LeaveManagement.Setting.LeavePolicy", new SubmoduleInfo(LeaveManagement_SettingLeavePolicy.All, LeaveManagement_SettingLeavePolicy.DisplayNames) },
			{ "HR.ProfessionalManagement", new SubmoduleInfo(ProfessionalManagement.All, ProfessionalManagement.DisplayNames) },
			{ "HR.PerformanceManagement", new SubmoduleInfo(PerformanceManagement.All, PerformanceManagement.DisplayNames) },
			{ "HR.PerformanceManagement.Appraisal", new SubmoduleInfo(Appraisal.All, Appraisal.DisplayNames) },
			{ "HR.PerformanceManagement.Pilot", new SubmoduleInfo(TeacherPerformancePilot.All, TeacherPerformancePilot.DisplayNames) },
			{ "HR.PerformanceManagement.Overview", new SubmoduleInfo(PerformanceManagement_Overview.All, PerformanceManagement_Overview.DisplayNames) },
			{ "HR.PerformanceManagement.Outcomes", new SubmoduleInfo(PerformanceManagement_Outcomes.All, PerformanceManagement_Outcomes.DisplayNames) },
			{ "HR.PerformanceManagement.Reports", new SubmoduleInfo(PerformanceManagement_Reports.All, PerformanceManagement_Reports.DisplayNames) },
			{ "HR.PerformanceManagement.Settings.Setup", new SubmoduleInfo(PerformanceManagement_Settings_Setup.All, PerformanceManagement_Settings_Setup.DisplayNames) },
			{ "HR.PerformanceManagement.ReviewEmployees", new SubmoduleInfo(PerformanceManagement_ReviewEmployees.All, PerformanceManagement_ReviewEmployees.DisplayNames) },
			{ "HR.PerformanceManagement.ManageCycles", new SubmoduleInfo(PerformanceManagement_ManageCycles.All, PerformanceManagement_ManageCycles.DisplayNames) },
			{ "HR.Reports", new SubmoduleInfo(Reports.All, Reports.DisplayNames) },
			{ "HR.Notification", new SubmoduleInfo(Notification.All, Notification.DisplayNames) }
		};
	}
}
