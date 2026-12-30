using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.HR.Audit;
using ShikshaMitra.HR.Payroll.RunPayroll;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Guids;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.HR.Payroll.Statutory;

/// <summary>Records that no TDS is due for an employee whose payroll row is waiting for TDS review.</summary>
public class SalaryTdsDecisionWorkflow(
	IRepository<SalaryTdsDecision, Guid> decisions,
	IRepository<PayrollRunItemSnapshot, Guid> snapshots,
	SalaryTdsReviewer reviewer,
	IPayrollInputRevisionStore fence,
	PayrollSelfActionGuard selfActions,
	PayrollReviewWorkflow reviews,
	PayrollScopedEmployeeResolver employeeScope,
	PayrollAcademicYearScopeResolver academicYears,
	PayrollSnapshotRefresher refresher,
	HrAuditWriter audit,
	IGuidGenerator guids,
	ICurrentTenant tenant) : ITransientDependency
{
	public async Task RecordAsync(SalaryTdsDecisionRequest request)
	{
		var (year, month, monthKey) = PayrollRunRules.ParseMonth(request.Month);
		var academicYearId = await academicYears.ResolveAsync(request.AcademicYearId, year, month);
		var targets = await employeeScope.ResolveScopedTargetIdsAsync(year, month, new List<Guid> { request.EmployeeId });
		await fence.LockAsync();
		await fence.LockMonthAsync(monthKey);
		await selfActions.EnsureIndependentAsync(targets);
		await reviews.EnsureReviewCanChangeAsync(monthKey, request.Month, targets);

		var snapshot = await snapshots.FindAsync(x => x.EmployeeId == request.EmployeeId && x.MonthYear == monthKey);
		if (snapshot == null || snapshot.IsLocked) throw new BusinessException(HRErrorCodes.SalaryTdsDecisionNotNeeded);
		var employees = await employeeScope.ResolveScopedEmployeesByIdsAsync(year, month, targets, false);
		var estimate = (await reviewer.EstimateAsync(
			[new SalaryTdsRow(snapshot.EmployeeId, snapshot.NetPay + snapshot.TotalDeduction, snapshot.FullGrossSalary)],
			employees, year, month))[snapshot.EmployeeId];
		var taxYear = SalaryTdsReview.TaxYear(year, month);
		var decision = await decisions.FindAsync(x => x.EmployeeId == request.EmployeeId && x.TaxYear == taxYear);
		var needsDecision = (JsonSerializer.Deserialize<List<string>>(snapshot.IssueCodesJson) ?? [])
			.Any(SalaryTdsReview.DecisionIssues.Contains);
		if (decision != null && decision.Covers(estimate) && decision.Reason == request.Reason.Trim())
		{
			// Another month can still show the issue from before this decision. Recalculating the row clears it.
			if (needsDecision) await RefreshAsync();
			return;
		}
		if (!needsDecision)
			throw new BusinessException(HRErrorCodes.SalaryTdsDecisionNotNeeded);

		if (decision == null)
		{
			decision = new SalaryTdsDecision(guids.Create(), tenant.Id, request.EmployeeId, taxYear, monthKey, estimate, request.Reason);
			await decisions.InsertAsync(decision, autoSave: true);
		}
		else
		{
			decision.Record(monthKey, estimate, request.Reason);
			await decisions.UpdateAsync(decision, autoSave: true);
		}
		await audit.WriteAsync(academicYearId, "salary_tds_decision", decision.Id, monthKey, "no_tds_due",
			"Recorded that no TDS is due for the tax year.", decision.Reason, context: new { decision.EmployeeId, decision.TaxYear });
		await RefreshAsync();

		Task RefreshAsync() => refresher.RefreshForEmployeeIdsAsync(monthKey, year, month, academicYearId, targets, preserveReviewedSnapshots: false);
	}
}
