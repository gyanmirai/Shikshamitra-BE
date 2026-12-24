using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.HR.Payroll.Statutory;
using Volo.Abp;
using Volo.Abp.Data;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

public partial class PayrollAdjustmentWorkflow
{
	private const string SalaryTdsEvidence = "SalaryTds2026";

	// Runs inside the existing employee scope and payroll month write lock.
	private async Task VerifySalaryTdsAsync(PayrollAdjustment adjustment, PayrollAdjustmentRequest request, string month)
	{
		var incomeTax = !request.IsEarning && SalaryTdsCalculator.IsIncomeTax(adjustment.Name);
		if (adjustment.HasProperty(SalaryTdsEvidence) && request.SalaryTds == null)
			throw new BusinessException(HRErrorCodes.SalaryTdsReviewRequired);
		if (!incomeTax && request.SalaryTds == null) return;

		var snapshot = await GetSnapshotAsync(month, adjustment.EmployeeId);
		if (snapshot == null || !incomeTax ||
			(JsonSerializer.Deserialize<List<RunPayrollComponentItem>>(snapshot.DeductionComponentsJson) ?? [])
				.Any(line => line.SourceLineId != adjustment.Id && SalaryTdsCalculator.IsIncomeTax(line.Name)))
			throw new BusinessException(HRErrorCodes.SalaryTdsReviewRequired);

		if (request.SalaryTds is not { } input) return; // Manually verified exception.
		if (!input.ConfirmedResidentSalaryOnly || adjustment.Name != "TDS" || request.EarningComponentId.HasValue)
			throw new BusinessException(HRErrorCodes.SalaryTdsReviewRequired);
		var (year, monthNumber, _) = PayrollRunRules.ParseMonth(request.Month);
		var result = SalaryTdsCalculator.Calculate(year, monthNumber, input.AnnualSalary, input.PriorWithholding);
		if (result.MonthlyTax <= 0m || result.MonthlyTax != adjustment.Amount)
			throw new BusinessException(HRErrorCodes.SalaryTdsReviewRequired);

		// Keep annual inputs off the payslip, exports and public response.
		adjustment.SetProperty(SalaryTdsEvidence, JsonSerializer.Serialize(new { input, result }));
		adjustment.SetSource("SALARY_TDS", null, false);
	}
}
