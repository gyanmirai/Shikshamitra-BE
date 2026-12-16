using System;
using Volo.Abp;

namespace ShikshaMitra.HR.Dashboard;

internal static class HRDashboardRefreshErrorFormatter
{
	public static string Format(Exception exception) => exception switch
	{
		BusinessException { Code: HRErrorCodes.PayrollPreviewNotFound or HRErrorCodes.PayrollPreviewStale
			or HRErrorCodes.PayrollAcademicYearNotFound or HRErrorCodes.PayrollMonthOutsideAcademicYear } =>
			"Prepare a current payroll preview for this month's staff scope, then refresh the dashboard.",
		BusinessException { Code: HRErrorCodes.DashboardScopeChanged } =>
			"Your staff scope has changed. Reopen the dashboard to refresh your view.",
		_ => "Dashboard refresh failed. Try again in a few minutes."
	};
}
