using ShikshaMitra.HR.Employees.Payroll;
using ShikshaMitra.HR.Payroll.Settings;
using ShikshaMitra.HR.Payroll.Templates;

namespace ShikshaMitra.HR.Payroll.Services;

public static class PayrollProvidentFundBasis
{
	public static bool IsEligible(EmployeePayrollComponent component, PfContributionBasis basis) =>
		component.IsEarning && !component.IsTemp &&
		(component.SemanticType == PayrollComponentSemanticType.Basic ||
		 basis == PfContributionBasis.BasicAndDearnessAllowance &&
		 component.SemanticType == PayrollComponentSemanticType.DearnessAllowance);
}
