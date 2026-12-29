using System;
using System.Text.Json;
using ShikshaMitra.HR.Payroll.RunPayroll;
using Volo.Abp;

namespace ShikshaMitra.HR.Payroll.Statutory;

/// <summary>Checks TDS entered with annual inputs. Payroll adjustments and payslip corrections share these rules.</summary>
internal static class ReviewedSalaryTds
{
	internal const string SourceType = "SALARY_TDS";
	internal const string ManualSourceType = "MANUAL_SALARY_TDS";
	internal const string SemanticType = "SalaryTds";

	internal static bool IsWithholding(string? sourceType) => sourceType is SourceType or ManualSourceType;

	// A reserved label is a validation error on a new ordinary deduction. It never authorizes withholding.
	internal static string? Classify(string name, bool isEarning, bool manual, SalaryTdsInput? calculated)
	{
		if ((manual && calculated != null) || (isEarning && (manual || calculated != null)))
			throw new BusinessException(HRErrorCodes.SalaryTdsReviewRequired);
		if (manual) return ManualSourceType;
		if (calculated != null) return SourceType;
		if (!isEarning && SalaryTdsCalculator.IsWithheldIncomeTax(name))
			throw new BusinessException(HRErrorCodes.SalaryTdsReviewRequired);
		return null;
	}

	// Pre-classification payslips used Ordinary for every one-off deduction and added a suffix at settlement.
	internal static bool WasWithheld(string? semanticType, int? classificationVersion, string name) =>
		semanticType == SemanticType || (classificationVersion == null && semanticType is (null or "Ordinary") &&
			SalaryTdsCalculator.IsWithheldIncomeTax(name));

	/// <returns>Evidence to keep with the line. Leave it off the payslip, exports and public responses.</returns>
	internal static string Verify(SalaryTdsPolicy? policy, SalaryTdsInput input, string name, decimal amount, Guid? earningComponentId, int year, int month)
	{
		if (policy == null || (input.RuleId.HasValue && input.RuleId != policy.Id) || !input.ConfirmedResidentSalaryOnly || name != "TDS" || earningComponentId.HasValue)
			throw new BusinessException(HRErrorCodes.SalaryTdsReviewRequired);
		var result = SalaryTdsCalculator.Calculate(policy, year, month, input.AnnualSalary, input.PriorWithholding);
		if (result.MonthlyTax <= 0m || result.MonthlyTax != amount)
			throw new BusinessException(HRErrorCodes.SalaryTdsReviewRequired);
		return JsonSerializer.Serialize(new { input, result, policy });
	}
}
