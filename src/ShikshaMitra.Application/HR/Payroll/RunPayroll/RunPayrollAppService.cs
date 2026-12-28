using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using ShikshaMitra.HR.Payroll.Statutory;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

[RemoteService(false)]
public class RunPayrollAppService : ApplicationService, IRunPayrollAppService
{
	private PayrollLockWorkflow LockWorkflow => LazyServiceProvider.LazyGetRequiredService<PayrollLockWorkflow>();
	private PayrollPreviewWorkflow PreviewWorkflow => LazyServiceProvider.LazyGetRequiredService<PayrollPreviewWorkflow>();
	private PayrollReviewWorkflow ReviewWorkflow => LazyServiceProvider.LazyGetRequiredService<PayrollReviewWorkflow>();
	private PayrollAdjustmentAppWorkflow AdjustmentWorkflow => LazyServiceProvider.LazyGetRequiredService<PayrollAdjustmentAppWorkflow>();
	private SalaryTdsDecisionWorkflow TdsDecisions => LazyServiceProvider.LazyGetRequiredService<SalaryTdsDecisionWorkflow>();
	private PayrollFinanceFunding Funding => LazyServiceProvider.LazyGetRequiredService<PayrollFinanceFunding>();
	private ShikshaMitra.Finance.FinanceScopeAccessService FinanceScope => LazyServiceProvider.LazyGetRequiredService<ShikshaMitra.Finance.FinanceScopeAccessService>();

	[Authorize(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_RunPayroll.View)]
	public Task<RunPayrollResponse> GetPreviewAsync(GetRunPayrollInput input) =>
		PreviewWorkflow.GetPreviewAsync(input);

	[Authorize(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_RunPayroll.View)]
	public Task<RunPayrollReadinessSummary> GetReadinessAsync(string month, Guid? academicYearId = null) =>
		PreviewWorkflow.GetReadinessAsync(month, academicYearId);

	[Authorize(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_RunPayroll.Lock)]
	public async Task<List<PayrollFundingOption>> GetFundingOptionsAsync(Guid academicYearId)
	{
		await FinanceScope.EnsureAcademicContextAccessibleAsync(academicYearId, null, null, null, null);
		return await Funding.GetOptionsAsync(academicYearId);
	}

	[UnitOfWork]
	[Authorize(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_RunPayroll.Lock)]
	public Task<PayrollLockResponse> LockPayrollAsync(RunPayrollRequest request) =>
		LockWorkflow.LockAsync(request);

	[Authorize(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_RunPayroll.Lock)]
	public Task<PayrollLockResponse?> GetLockResultAsync(Guid operationId) =>
		LockWorkflow.GetResultAsync(operationId);

	[Authorize(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_RunPayroll.Add)]
	public Task<PayrollLockResponse> MarkReviewedAsync(PayrollRunReviewRequest request) =>
		ReviewWorkflow.MarkReviewedAsync(request);

	[Authorize(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_RunPayroll.Add)]
	public Task<PayrollLockResponse> UnmarkReviewedAsync(PayrollRunReviewRequest request) =>
		ReviewWorkflow.UnmarkReviewedAsync(request);

	[Authorize(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_RunPayroll.View)]
	public Task<List<PayrollAdjustmentDto>> GetAdjustmentsAsync(string month, Guid? employeeId = null, Guid? academicYearId = null) =>
		AdjustmentWorkflow.GetAdjustmentsAsync(month, employeeId, academicYearId);

	[Authorize(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_RunPayroll.Adjustments)]
	public Task<List<PayrollAdjustmentEarningOption>> GetAdjustmentEarningOptionsAsync() => AdjustmentWorkflow.GetEarningOptionsAsync();

	[Authorize(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_RunPayroll.Adjustments)]
	public Task<PayrollAdjustmentDto> CreateAdjustmentAsync(PayrollAdjustmentRequest request) =>
		AdjustmentWorkflow.CreateAdjustmentAsync(request);

	[Authorize(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_RunPayroll.Adjustments)]
	public Task<PayrollAdjustmentDto> UpdateAdjustmentAsync(Guid id, PayrollAdjustmentRequest request) =>
		AdjustmentWorkflow.UpdateAdjustmentAsync(id, request);

	[Authorize(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_RunPayroll.Adjustments)]
	public Task DeleteAdjustmentAsync(Guid id) =>
		AdjustmentWorkflow.DeleteAdjustmentAsync(id);

	[Authorize(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_RunPayroll.Adjustments)]
	public Task RecordNoTdsDueAsync(SalaryTdsDecisionRequest request) => TdsDecisions.RecordAsync(request);
}
