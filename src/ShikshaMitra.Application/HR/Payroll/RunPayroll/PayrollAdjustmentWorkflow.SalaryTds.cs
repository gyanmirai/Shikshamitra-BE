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
		var (year, monthNumber, _) = PayrollRunRules.ParseMonth(request.Month);
		adjustment.SetProperty(SalaryTdsEvidence, ReviewedSalaryTds.Verify(input, adjustment.Name, adjustment.Amount,
			request.EarningComponentId, year, monthNumber));
		adjustment.SetSource(ReviewedSalaryTds.SourceType, null, false);
	}
}
