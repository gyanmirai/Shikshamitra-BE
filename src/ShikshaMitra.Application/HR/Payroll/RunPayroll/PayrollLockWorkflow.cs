using Microsoft.Extensions.Logging;
using ShikshaMitra.Common;
using ShikshaMitra.HR.Audit;
using ShikshaMitra.HR.Payroll.SalarySlips;
using ShikshaMitra.HR.Payroll.Services;
using ShikshaMitra.HR.Payroll.Statutory;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Guids;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

public partial class PayrollLockWorkflow(
	PayrollPreviewReviewGuard previewGuard,
	PayrollApprovalAccess approvalAccess,
	PayrollSectionReviewLockGuard sectionReviewLock,
	ISalarySlipRepository salarySlipRepository,
	PayrollCalendarResolver payrollCalendarResolver,
	HrAuditWriter auditWriter,
	PayrollIneligibleRowCleaner ineligibleRowCleaner,
	PayrollScopedEmployeeResolver scopedEmployeeResolver,
	PayrollRunSnapshotStore snapshotStore,
	IUnitOfWorkManager uows,
	PayrollSnapshotLockProvider snapshotLockProvider,
	PayrollLockBatchProcessor batchProcessor,
	PayslipIssuanceService issuance,
	EsiContinuityInvalidator continuityInvalidator,
	PayrollAcademicYearScopeResolver academicYearScopeResolver,
	PayrollLockReceipts lockReceipts,
	PayrollSubmissionEvidence submissionEvidence,
	PayrollFinanceFunding funding,
	IPayrollInputRevisionStore revisions,
	IGuidGenerator guidGenerator,
	ILogger<PayrollLockWorkflow> logger)
	: ITransientDependency
{
	public async Task<PayrollLockResponse> LockAsync(RunPayrollRequest request)
	{
		var (year, month, internalMonthYear) = PayrollRunRules.ParseMonth(request.Month);
		return await snapshotLockProvider.WithMonthLockAsync(
			internalMonthYear,
			async checkLease =>
			{
				using var transaction = uows.Begin(requiresNew: true, isTransactional: true);
				if (request.OperationId is { } operationId)
				{
					if (await lockReceipts.TryReplayAsync(operationId, request, internalMonthYear) is { } saved)
					{
						await transaction.CompleteAsync();
						return saved;
					}
				}

				var academicYearId = await academicYearScopeResolver.ResolveAsync(request.AcademicYearId, year, month);
				var (response, outcomes) = await LockCoreAsync(request, year, month, internalMonthYear, academicYearId);
				if (request.OperationId is { } key)
					await lockReceipts.SaveAsync(key, request, internalMonthYear, academicYearId, response, outcomes);
				await checkLease();
				await transaction.CompleteAsync();
				return response;
			});
	}

	internal async Task<PayrollLockResponse?> GetResultAsync(Guid operationId)
	{
		using var transaction = uows.Begin(requiresNew: true, isTransactional: true);
		var result = await lockReceipts.GetResultAsync(operationId);
		await transaction.CompleteAsync();
		return result;
	}

}
