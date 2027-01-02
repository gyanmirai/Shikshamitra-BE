using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

/// <summary>Own the direct close lease, review checks, receipt and transaction boundary.</summary>
public class PayrollLockWorkflow(
	PayrollPreviewReviewGuard previewGuard,
	PayrollApprovalAccess approvalAccess,
	IUnitOfWorkManager uows,
	PayrollSnapshotLockProvider snapshotLockProvider,
	PayrollAcademicYearScopeResolver academicYearScopeResolver,
	PayrollLockReceipts lockReceipts,
	PayrollLockPreparation preparation,
	PayrollLockIssuance issuance,
	ILogger<PayrollLockWorkflow> logger) : ITransientDependency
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

	private async Task<(PayrollLockResponse Response, IReadOnlyList<PayrollReceiptOutcome> Outcomes)> LockCoreAsync(
		RunPayrollRequest request,
		int year,
		int month,
		string internalMonthYear,
		Guid? academicYearId)
	{
		var snapshotByEmployee = await previewGuard.EnsureCurrentAsync(request.PreviewRunId, request.Month, academicYearId, request.EmployeeIds);
		var sectionReview = (await approvalAccess.ReadSettingsAsync())?.Mode == PayrollApprovalSettings.SectionReview;
		if (!sectionReview) await approvalAccess.EnsureLegacyIssuanceAsync();
		await previewGuard.EnsureReviewedAsync(request.PreviewRunId, request.EmployeeIds!, approvalAccess.ActorId);
		using var scope = logger.BeginScope(new Dictionary<string, object>
		{
			["Month"] = request.Month,
			["Year"] = year,
			["MonthNum"] = month,
			["OperationType"] = "PayrollLock",
			["PreviewRunId"] = request.PreviewRunId
		});

		logger.LogInformation("Starting payroll lock operation for {Month}", request.Month);
		var plan = await preparation.PrepareAsync(request, year, month, internalMonthYear, academicYearId, snapshotByEmployee);
		return await issuance.IssueAsync(request, year, month, internalMonthYear, plan, sectionReview);
	}
}
