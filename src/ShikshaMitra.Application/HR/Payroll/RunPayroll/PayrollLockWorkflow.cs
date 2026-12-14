using Microsoft.Extensions.Logging;
using ShikshaMitra.Common;
using ShikshaMitra.HR.Audit;
using ShikshaMitra.HR.Payroll.SalarySlips;
using ShikshaMitra.HR.Payroll.Services;
using ShikshaMitra.HR.Payroll.Statutory;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Guids;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

public class PayrollLockWorkflow(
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
	IRepository<PayrollCommandReceipt, Guid> receipts,
	IPayrollInputRevisionStore revisions,
	PayrollPreviewRunAppService previews,
	IGuidGenerator guidGenerator,
	ILogger<PayrollLockWorkflow> logger)
	: ITransientDependency
{
	private const string LockCommand = "DIRECT_LOCK";

	public async Task<PayrollLockResponse> LockAsync(RunPayrollRequest request)
	{
		var (year, month, internalMonthYear) = PayrollRunRules.ParseMonth(request.Month);
		var academicYearId = await academicYearScopeResolver.ResolveAsync(request.AcademicYearId, year, month);

		return await snapshotLockProvider.WithMonthLockAsync(
			internalMonthYear,
			async checkLease =>
			{
				using var transaction = uows.Begin(requiresNew: true, isTransactional: true);
				string? fingerprint = null;
				if (request.OperationId is { } operationId)
				{
					// The tenant fence also serializes reuse of the same key for different months.
					await revisions.LockAsync();
					fingerprint = PayrollSubmissionEvidence.Fingerprint(new
					{
						Month = internalMonthYear, AcademicYearId = academicYearId, request.PreviewRunId,
						EmployeeIds = request.EmployeeIds?.Distinct().OrderBy(id => id).ToArray(),
						Reason = request.SectionReviewOverrideReason?.Trim()
					});
					var receipt = await FindReceiptAsync(operationId);
					if (receipt != null)
					{
						if (receipt.Fingerprint != fingerprint) throw new BusinessException("PAYROLL_COMMAND_KEY_CONFLICT");
						var saved = await ReadReceiptAsync(receipt);
						await transaction.CompleteAsync();
						return saved;
					}
				}

				var response = await LockCoreAsync(request, year, month, internalMonthYear, academicYearId);
				if (request.OperationId is { } key)
					await receipts.InsertAsync(new PayrollCommandReceipt(guidGenerator.Create(), approvalAccess.TenantId,
						approvalAccess.ActorId, LockCommand, key, fingerprint!, request.PreviewRunId, JsonSerializer.Serialize(response)));
				await checkLease();
				await transaction.CompleteAsync();
				return response;
			});
	}

	internal async Task<PayrollLockResponse?> GetResultAsync(Guid operationId) =>
		await FindReceiptAsync(operationId) is { } receipt ? await ReadReceiptAsync(receipt) : null;

	private Task<PayrollCommandReceipt?> FindReceiptAsync(Guid operationId) =>
		receipts.FindAsync(x => x.TenantId == approvalAccess.TenantId && x.ActorId == approvalAccess.ActorId
			&& x.Command == LockCommand && x.Key == operationId);

	private async Task<PayrollLockResponse> ReadReceiptAsync(PayrollCommandReceipt receipt)
	{
		await previews.GetAuthorizedRunAsync(receipt.ResultId);
		return JsonSerializer.Deserialize<PayrollLockResponse>(receipt.ResultJson)!;
	}

	private async Task<PayrollLockResponse> LockCoreAsync(
		RunPayrollRequest request,
		int year,
		int month,
		string internalMonthYear,
		Guid? academicYearId)
	{
		await previewGuard.EnsureCurrentAsync(request.PreviewRunId, request.Month, academicYearId, request.EmployeeIds);
		var sectionReview = (await approvalAccess.ReadSettingsAsync())?.Mode == PayrollApprovalSettings.SectionReview;
		if (!sectionReview) await approvalAccess.EnsureLegacyIssuanceAsync();
		await previewGuard.EnsureReviewedAsync(request.PreviewRunId, request.EmployeeIds!);
		using var scope = logger.BeginScope(new Dictionary<string, object>
		{
			["Month"] = request.Month,
			["Year"] = year,
			["MonthNum"] = month,
			["OperationType"] = "PayrollLock",
			["PreviewRunId"] = request.PreviewRunId
		});

		logger.LogInformation("Starting payroll lock operation for {Month}", request.Month);

		var allScopedEmployees = await scopedEmployeeResolver.GetScopedEmployeesAsync(includeUnknownStageEmployees: false);
		var eligibleEmployees = await scopedEmployeeResolver.GetScopedPayrollEmployeesAsync(year, month, includeUnknownStageEmployees: false);
		await ineligibleRowCleaner.CleanupAsync(internalMonthYear, allScopedEmployees, eligibleEmployees);
		var scopedEmployees = eligibleEmployees
			.Select(e => new PayrollTargetEmployee(e.Id, e.EmployeeCode, e.EmployeeName))
			.ToList();

		if (scopedEmployees.Count == 0)
		{
			logger.LogWarning("No active employees found for payroll generation in {Month}", request.Month);
			throw new BusinessException(HRErrorCodes.PayrollNoEmployees)
				.WithData("month", request.Month);
		}

		var targetEmployees = PayrollTargetEmployeeResolver.ResolvePayrollLockTargetEmployees(
			allScopedEmployees.Select(e => new PayrollTargetEmployee(e.Id, e.EmployeeCode, e.EmployeeName)).ToList(),
			scopedEmployees,
			request.EmployeeIds,
			request.Month);
		var lockCalendar = await payrollCalendarResolver.ResolveAsync(year, month, academicYearId);

		var targetEmployeeIds = targetEmployees.Select(e => e.Id).ToArray();
		var existingSlips = await salarySlipRepository.GetListAsync(x =>
			x.MonthYear == internalMonthYear && Enumerable.Contains(targetEmployeeIds, x.EmployeeId));
		PayrollLockPreconditionGuard.EnsureNoFinalizedSlips(targetEmployeeIds, existingSlips, request.Month);

		var employees = targetEmployees;

		var snapshotByEmployee = (await snapshotStore.GetForEmployeesAsync(internalMonthYear, targetEmployeeIds))
			.ToDictionary(x => x.EmployeeId, x => x);
		PayrollLockPreconditionGuard.EnsureReviewed(targetEmployeeIds, snapshotByEmployee, request.Month);
		PayrollLockPreconditionGuard.EnsureNoBlockingSetupIssues(targetEmployeeIds, snapshotByEmployee, request.Month);
		var sectionReviewPlan = sectionReview
			? await sectionReviewLock.PrepareAsync(request, internalMonthYear, targetEmployeeIds)
			: null;

		logger.LogInformation(
			"Generating salary slips from reviewed payroll snapshots for {ProcessCount} staff",
			employees.Count);

		await issuance.EnsureSchoolConfiguredAsync();
		var result = await batchProcessor.ProcessAsync(employees, snapshotByEmployee, request.Month, requireAll: sectionReview);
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
			lockCalendar.AcademicYearId,
			"payroll_run",
			guidGenerator.Create(),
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
				employeeCount = employees.Count,
				generatedCount = result.GeneratedCount,
				skippedCount = result.SkippedCount,
				failedCount = result.FailedCount,
				sectionReviewOverrideBatchCount = sectionReviewPlan?.OverrideBatchCount ?? 0,
				hasPolicyMetadataSnapshots = snapshotByEmployee.Values.Any(x => x.PayrollPolicyId.HasValue || x.AttendancePolicyId.HasValue || x.WorkCalendarPolicyId.HasValue)
			});
		return response;
	}
}
