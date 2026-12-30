using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using ShikshaMitra.HR.Payroll.SalarySlips;
using ShikshaMitra.HR.Payroll.Services;
using Volo.Abp;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

/// <summary>Recheck the complete selected roster and its live evidence under the school's revision lock.</summary>
public sealed class PayrollLockPreparation(
	PayrollScopedEmployeeResolver scopedEmployeeResolver,
	PayrollIneligibleRowCleaner ineligibleRowCleaner,
	PayrollCalendarResolver payrollCalendarResolver,
	ISalarySlipRepository salarySlipRepository,
	IPayrollInputRevisionStore revisions,
	PayrollSubmissionEvidence submissionEvidence,
	PayrollApprovalAccess approvalAccess,
	ILogger<PayrollLockWorkflow> logger) : ITransientDependency
{
	internal async Task<PayrollLockPlan> PrepareAsync(
		RunPayrollRequest request, int year, int month, string internalMonthYear, Guid? academicYearId,
		IReadOnlyDictionary<Guid, PayrollRunItemSnapshot> snapshotByEmployee)
	{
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

		PayrollLockPreconditionGuard.EnsureReviewed(targetEmployeeIds, snapshotByEmployee, request.Month);
		PayrollLockPreconditionGuard.EnsureNoBlockingSetupIssues(targetEmployeeIds, snapshotByEmployee, request.Month);
		var revision = await revisions.ReadMonthAsync(internalMonthYear);
		var tenantId = approvalAccess.TenantId;
		var verified = await submissionEvidence.ReadCurrentAsync(tenantId, request.PreviewRunId,
			revision, internalMonthYear, academicYearId, targetEmployeeIds);
		if (verified is null) throw new BusinessException(HRErrorCodes.PayrollPreviewStale);
		return new PayrollLockPlan(tenantId, revision, lockCalendar.AcademicYearId, targetEmployees, targetEmployeeIds,
			verified.ToDictionary(row => row.Preview.EmployeeId, row => row.Snapshot), existingSlips);
	}
}

/// <summary>Transaction-local evidence. The snapshots and existing slips remain tracked until close commits.</summary>
internal sealed record PayrollLockPlan(
	Guid TenantId,
	Guid InputRevision,
	Guid? FundingYearId,
	IReadOnlyList<PayrollTargetEmployee> Employees,
	Guid[] EmployeeIds,
	IReadOnlyDictionary<Guid, PayrollRunItemSnapshot> Snapshots,
	IReadOnlyList<SalarySlip> ExistingSlips);
