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
	private const string SalaryTdsEvidence = "SalaryTdsEvidence";

	// Runs inside the existing employee scope and payroll month write lock.
	private async Task VerifySalaryTdsAsync(PayrollAdjustment adjustment, PayrollAdjustmentRequest request, string month)
	{
		var source = ReviewedSalaryTds.Classify(adjustment.Name, request.IsEarning, request.IsManualSalaryTds, request.SalaryTds);
		if (adjustment.HasProperty(SalaryTdsEvidence) && request.SalaryTds == null)
			throw new BusinessException(HRErrorCodes.SalaryTdsReviewRequired);
		if (source == null)
		{
			if (ReviewedSalaryTds.IsWithholding(adjustment.SourceType))
				throw new BusinessException(HRErrorCodes.SalaryTdsReviewRequired);
			return;
		}

		var snapshot = await GetSnapshotAsync(month, adjustment.EmployeeId);
		if (snapshot == null ||
			(JsonSerializer.Deserialize<List<RunPayrollComponentItem>>(snapshot.DeductionComponentsJson) ?? [])
				.Any(line => line.SourceLineId != adjustment.Id && SalaryTdsReviewer.IsWithholding(line)))
			throw new BusinessException(HRErrorCodes.SalaryTdsReviewRequired);

		adjustment.SetSource(source, null, false);
		if (request.SalaryTds is not { } input) return;
		var (year, monthNumber, _) = PayrollRunRules.ParseMonth(request.Month);
		adjustment.SetProperty(SalaryTdsEvidence, ReviewedSalaryTds.Verify(await tdsRules.ReadAsync(year, monthNumber), input, adjustment.Name, adjustment.Amount,
			request.EarningComponentId, year, monthNumber));
	}
}
