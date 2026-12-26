using System;
using System.Text.Json;
using ShikshaMitra.HR.Payroll.RunPayroll;
using Volo.Abp;

namespace ShikshaMitra.HR.Payroll.Statutory;

/// <summary>Checks TDS entered with annual inputs. Payroll adjustments and payslip corrections share these rules.</summary>
internal static class ReviewedSalaryTds
{
	internal const string SourceType = "SALARY_TDS";

	/// <returns>Evidence to keep with the line. Leave it off the payslip, exports and public responses.</returns>
	internal static string Verify(SalaryTdsInput input, string name, decimal amount, Guid? earningComponentId, int year, int month)
	{
		if (!input.ConfirmedResidentSalaryOnly || name != "TDS" || earningComponentId.HasValue)
			throw new BusinessException(HRErrorCodes.SalaryTdsReviewRequired);
		var result = SalaryTdsCalculator.Calculate(year, month, input.AnnualSalary, input.PriorWithholding);
		if (result.MonthlyTax <= 0m || result.MonthlyTax != amount)
			throw new BusinessException(HRErrorCodes.SalaryTdsReviewRequired);
		return JsonSerializer.Serialize(new { input, result });
	}
}
