using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

public interface IRunPayrollAppService : IApplicationService
{
	Task<RunPayrollResponse> GetPreviewAsync(GetRunPayrollInput input);

	Task<RunPayrollReadinessSummary> GetReadinessAsync(string month, Guid? academicYearId = null);

	Task<List<PayrollFundingOption>> GetFundingOptionsAsync(Guid academicYearId);

	Task<PayrollLockResponse> LockPayrollAsync(RunPayrollRequest request);
	Task<PayrollLockResponse?> GetLockResultAsync(Guid operationId);

	Task<PayrollLockResponse> MarkReviewedAsync(PayrollRunReviewRequest request);

	Task<PayrollLockResponse> UnmarkReviewedAsync(PayrollRunReviewRequest request);

	Task<List<PayrollAdjustmentDto>> GetAdjustmentsAsync(string month, Guid? employeeId = null, Guid? academicYearId = null);
	Task<List<PayrollAdjustmentEarningOption>> GetAdjustmentEarningOptionsAsync();

	Task<PayrollAdjustmentDto> CreateAdjustmentAsync(PayrollAdjustmentRequest request);

	Task<PayrollAdjustmentDto> UpdateAdjustmentAsync(Guid id, PayrollAdjustmentRequest request);

	Task DeleteAdjustmentAsync(Guid id);

	Task<bool> HasTdsRulesAsync(string month);

	Task<SalaryTdsPreview> PreviewTdsAsync(SalaryTdsPreviewRequest request);

	Task RecordNoTdsDueAsync(SalaryTdsDecisionRequest request);
}
