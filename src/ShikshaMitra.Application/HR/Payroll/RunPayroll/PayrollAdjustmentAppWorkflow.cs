using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Volo.Abp.Application.Services;
using Volo.Abp.DependencyInjection;
using Volo.Abp;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

[RemoteService(false)]
public class PayrollAdjustmentAppWorkflow(
	PayrollSelfActionGuard selfActions,
	IPayrollInputRevisionStore revisions,
	PayrollAdjustmentReader adjustmentReader,
	PayrollAdjustmentWorkflow adjustmentWorkflow,
	PayrollScopedEmployeeResolver scopedEmployeeResolver,
	PayrollSnapshotRefresher snapshotRefresher,
	PayrollAcademicYearScopeResolver academicYearScopeResolver,
	PayrollReviewWorkflow reviewWorkflow) : ApplicationService, ITransientDependency
{
	public Task<List<PayrollAdjustmentEarningOption>> GetEarningOptionsAsync() => adjustmentReader.GetEarningOptionsAsync();

	public async Task<List<PayrollAdjustmentDto>> GetAdjustmentsAsync(
		string month,
		Guid? employeeId = null,
		Guid? academicYearId = null)
	{
		var (year, monthNumber, internalMonthYear) = PayrollRunRules.ParseMonth(month);
		await academicYearScopeResolver.ResolveAsync(academicYearId, year, monthNumber);
		var employeeIds = await scopedEmployeeResolver.ResolveScopedTargetIdsAsync(
			year, monthNumber, employeeId.HasValue ? [employeeId.Value] : null);

		return await adjustmentReader.GetListAsync(internalMonthYear, employeeIds);
	}

	public async Task<PayrollAdjustmentDto> CreateAdjustmentAsync(PayrollAdjustmentRequest request)
	{
		var (year, month, internalMonthYear) = PayrollRunRules.ParseMonth(request.Month);
		var academicYearId = await academicYearScopeResolver.ResolveAsync(request.AcademicYearId, year, month);
		var targetIds = await scopedEmployeeResolver.ResolveScopedTargetIdsAsync(year, month, new List<Guid> { request.EmployeeId });
		await EnsureAdjustmentAllowedAsync(internalMonthYear, request.Month, targetIds);
		var adjustment = await adjustmentWorkflow.CreateAsync(request, internalMonthYear);
		await snapshotRefresher.RefreshForEmployeeIdsAsync(
			internalMonthYear,
			year,
			month,
			academicYearId,
			new[] { request.EmployeeId },
			preserveReviewedSnapshots: false);
		return adjustment;
	}

	public async Task<PayrollAdjustmentDto> UpdateAdjustmentAsync(Guid id, PayrollAdjustmentRequest request)
	{
		var (year, month, internalMonthYear) = PayrollRunRules.ParseMonth(request.Month);
		var academicYearId = await academicYearScopeResolver.ResolveAsync(request.AcademicYearId, year, month);
		var targetIds = await scopedEmployeeResolver.ResolveScopedTargetIdsAsync(year, month, new List<Guid> { request.EmployeeId });
		await EnsureAdjustmentAllowedAsync(internalMonthYear, request.Month, targetIds);
		var adjustment = await adjustmentWorkflow.UpdateAsync(id, request, internalMonthYear);
		await snapshotRefresher.RefreshForEmployeeIdsAsync(
			internalMonthYear,
			year,
			month,
			academicYearId,
			new[] { request.EmployeeId },
			preserveReviewedSnapshots: false);
		return adjustment;
	}

	private async Task EnsureAdjustmentAllowedAsync(string month, string requestMonth, List<Guid> targetIds)
	{
		await revisions.LockMonthAsync(month);
		await selfActions.EnsureIndependentAsync(targetIds);
		await reviewWorkflow.EnsureReviewCanChangeAsync(month, requestMonth, targetIds);
	}

	public async Task DeleteAdjustmentAsync(Guid id)
	{
		var adjustment = await adjustmentReader.GetOrThrowAsync(id);
		var (year, month, internalMonthYear) = PayrollRunRules.ParseMonth(adjustment.MonthYear);
		var targetIds = await scopedEmployeeResolver.ResolveScopedTargetIdsAsync(year, month, new List<Guid> { adjustment.EmployeeId });
		await EnsureAdjustmentAllowedAsync(internalMonthYear, adjustment.MonthYear, targetIds);
		adjustment = await adjustmentWorkflow.DeleteAsync(id);
		await snapshotRefresher.RefreshForEmployeeIdsAsync(
			internalMonthYear,
			year,
			month,
			null,
			new[] { adjustment.EmployeeId },
			preserveReviewedSnapshots: false);
	}
}
