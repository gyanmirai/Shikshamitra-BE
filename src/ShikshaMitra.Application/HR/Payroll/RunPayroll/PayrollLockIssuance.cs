using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using ShikshaMitra.HR.Audit;
using ShikshaMitra.HR.Payroll.SalarySlips;
using ShikshaMitra.HR.Payroll.Statutory;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Guids;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

/// <summary>Issue the checked selection and post only issued net pay within the caller's close transaction.</summary>
public sealed class PayrollLockIssuance(
	PayrollSectionReviewLockGuard sectionReviewLock,
	PayrollFinanceFunding funding,
	PayslipIssuanceService issuance,
	IGuidGenerator guidGenerator,
	PayrollLockBatchProcessor batchProcessor,
	ISalarySlipRepository salarySlipRepository,
	EsiContinuityInvalidator continuityInvalidator,
	HrAuditWriter auditWriter,
	ILogger<PayrollLockWorkflow> logger) : ITransientDependency
{
	internal async Task<(PayrollLockResponse Response, IReadOnlyList<PayrollReceiptOutcome> Outcomes)> IssueAsync(
		RunPayrollRequest request, int year, int month, string internalMonthYear, PayrollLockPlan plan, bool sectionReview)
	{
		var employees = plan.Employees;
		var targetEmployeeIds = plan.EmployeeIds;
		var snapshotByEmployee = plan.Snapshots;
		var sectionReviewPlan = sectionReview
			? await sectionReviewLock.PrepareAsync(request, internalMonthYear, targetEmployeeIds)
			: null;

		logger.LogInformation(
			"Generating salary slips from reviewed payroll snapshots for {ProcessCount} staff",
			employees.Count);

		var payingBank = await funding.RequireFundsAsync(plan.FundingYearId ?? throw new BusinessException("Finance:PayrollCategoryMissing"),
			request.BankAccountId, snapshotByEmployee.Values.Sum(x => x.NetPay));
		await issuance.EnsureSchoolConfiguredAsync();
		var payrollBatchId = guidGenerator.Create();
		// EnsureCurrentAsync holds the school and month revision locks through issuance and commit.
		var checkedMonth = new PayrollLockReadSet(plan.TenantId, internalMonthYear, plan.InputRevision,
			plan.ExistingSlips.ToDictionary(x => x.EmployeeId));
		var result = await batchProcessor.ProcessAsync(employees, snapshotByEmployee, request.Month,
			new PayrollExpenseLink(payrollBatchId, payingBank.Id), requireAll: sectionReview, checkedMonth: checkedMonth);
		if (sectionReviewPlan != null)
		{
			var issued = await salarySlipRepository.GetListAsync(x =>
				x.MonthYear == internalMonthYear && Enumerable.Contains(targetEmployeeIds, x.EmployeeId) &&
				x.Status == SalarySlipStatus.Finalized);
			if (result.GeneratedCount != targetEmployeeIds.Length || issued.Count != targetEmployeeIds.Length ||
				issued.Select(x => x.EmployeeId).Distinct().Count() != targetEmployeeIds.Length ||
				issued.Any(x => x.NetSalary != snapshotByEmployee[x.EmployeeId].NetPay))
				throw new BusinessException("PAYROLL_SUBMISSION_ISSUANCE_MISMATCH");
			await sectionReviewLock.RecordOverridesAsync(sectionReviewPlan);
		}
		var issuedIds = result.Outcomes.Where(x => x.Kind == PayrollReceiptOutcomeKind.Issued).Select(x => x.EmployeeId).ToArray();
		var issuedNetPay = issuedIds.Sum(id => snapshotByEmployee[id].NetPay);
		if (issuedIds.Length > 0)
			await payingBank.RecordAsync(payrollBatchId, request.Month, issuedNetPay, issuedIds.Length);
		await continuityInvalidator.InvalidateAsync(internalMonthYear, targetEmployeeIds);

		if (result.GeneratedCount == 0 && result.FailedCount == employees.Count)
		{
			logger.LogError(
				"Payroll generation failed for all {Count} staff in {Month}",
				employees.Count, request.Month);
			result.ThrowIfCompleteFailure(employees.Count, request.Month);
		}

		logger.LogInformation(
			"Payroll lock completed for {Month}. Generated: {Generated}, Skipped: {Skipped}, Failed: {Failed}, Total: {Total}",
			request.Month, result.GeneratedCount, result.SkippedCount, result.FailedCount, result.TotalProcessed);

		var response = new PayrollLockResponse
		{
			Message = result.BuildResponseMessage(),
			Month = request.Month,
			WasAlreadyLocked = false,
			EmployeesProcessed = result.GeneratedCount,
			EmployeesSkipped = result.SkippedCount,
			EmployeesFailed = result.FailedCount,
			Errors = result.BuildResponseErrors()
		};
		await auditWriter.WriteAsync(
			plan.FundingYearId,
			"payroll_run",
			payrollBatchId,
			internalMonthYear,
			result.FailedCount > 0 ? HrAuditTrailQuery.PayrollPartiallyLockedAction : HrAuditTrailQuery.PayrollLockedAction,
			result.FailedCount > 0
				? $"Partially locked payroll for {request.Month}. {result.FailedCount} staff require retry."
				: $"Locked payroll for {request.Month}.",
			reason: sectionReviewPlan?.OverrideReason,
			context: new
			{
				RequestedMonth = request.Month,
				Year = year,
				MonthNumber = month,
				previewRunId = request.PreviewRunId,
				bankAccountId = payingBank.Id,
				payrollExpenseAmount = issuedNetPay,
				employeeCount = employees.Count,
				generatedCount = result.GeneratedCount,
				skippedCount = result.SkippedCount,
				failedCount = result.FailedCount,
				sectionReviewOverrideBatchCount = sectionReviewPlan?.OverrideBatchCount ?? 0,
				hasPolicyMetadataSnapshots = snapshotByEmployee.Values.Any(x => x.PayrollPolicyId.HasValue || x.AttendancePolicyId.HasValue || x.WorkCalendarPolicyId.HasValue)
			});
		return (response, result.Outcomes);
	}
}
