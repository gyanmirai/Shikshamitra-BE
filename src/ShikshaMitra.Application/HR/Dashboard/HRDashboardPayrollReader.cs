using System;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.Security.UserScope;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;

namespace ShikshaMitra.HR.Dashboard;

public class HRDashboardPayrollReader(
	PayrollScopedEmployeeResolver scopeResolver,
	PayrollMonthCoverageReader coverage,
	PayrollAcademicYearScopeResolver academicYears,
	IRepository<PayrollPreviewRun, Guid> runs,
	IRepository<PayrollPreviewEmployee, Guid> employees,
	IRepository<PayrollRunReview, Guid> reviews,
	IPayrollInputRevisionStore revisions,
	IAsyncQueryableExecuter queries) : ITransientDependency
{
	public async Task<HRDashboardPayrollPreviewDto> BuildAsync(DateOnly date, UserScopeContext scope)
	{
		var month = date.ToString("yyyy-MM", CultureInfo.InvariantCulture);
		var staff = await scopeResolver.BuildEmployeeQueryAsync(scope, includeUnknownStageEmployees: false);
		var eligible = await PayrollScopedEmployeeResolver.ReadEligibleIdsAsync(staff, date.Year, date.Month, queries);
		var issued = (await queries.ToListAsync((await coverage.GetIssuedAsync(month, staff))
			.Select(slip => slip.EmployeeId).Distinct())).ToHashSet();
		var total = eligible.Union(issued).Count();
		if (total > 0 && issued.Count == total)
		{
			return ToPreview(PayrollReadinessProjector.BuildSummary(month, [], true, total, issued.Count));
		}

		// The dashboard has no year selector. Validate the latest successful run's year against the school month.
		var fingerprint = PayrollPreviewRunAppService.ScopeFingerprint(eligible);
		var run = await queries.FirstOrDefaultAsync((await runs.GetQueryableAsync())
			.Where(x => x.Month == month && x.ScopeFingerprint == fingerprint && x.Status == "SUCCEEDED")
			.OrderByDescending(x => x.CreatedAtUtc).ThenByDescending(x => x.Id))
			?? throw new BusinessException(HRErrorCodes.PayrollPreviewNotFound);
		await academicYears.ResolveAsync(run.AcademicYearId, date.Year, date.Month);
		if (!run.HasCurrentCalculationVersion || run.EmployeeCount != eligible.Count)
			throw new BusinessException(HRErrorCodes.PayrollPreviewStale);

		// A run's stored totals predate later reviews and issuance. Never load individual salary details.
		var reviewed = (await reviews.GetQueryableAsync()).Where(x => x.PreviewRunId == run.Id);
		var rows = await queries.ToListAsync((await employees.GetQueryableAsync())
			.Where(x => x.RunId == run.Id)
			.Select(x => new
			{
				x.EmployeeId, x.RegisterIssueCodes,
				Reviewed = reviewed.Any(review => review.EmployeeId == x.EmployeeId)
			}));
		if (rows.Count != eligible.Count || !eligible.ToHashSet().SetEquals(rows.Select(x => x.EmployeeId))
			|| run.InputRevision != await revisions.ReadAsync())
			throw new BusinessException(HRErrorCodes.PayrollPreviewStale);

		var pending = rows.Where(row => !issued.Contains(row.EmployeeId))
			.Select(row => new RunPayrollItem
			{
				IssueCodes = [.. row.RegisterIssueCodes],
				ReviewStatus = row.Reviewed ? ReviewStatuses.Reviewed : ReviewStatuses.Pending
			}).ToList();
		return ToPreview(PayrollReadinessProjector.BuildSummary(month, pending, false, total, issued.Count));
	}

	private static HRDashboardPayrollPreviewDto ToPreview(RunPayrollReadinessSummary readiness)
	{
		return new HRDashboardPayrollPreviewDto
		{
			Month = readiness.Month,
			CanPreview = readiness.CanPreview,
			CanLock = readiness.CanLock,
			EmployeeCount = readiness.EmployeeCount,
			ReviewedCount = readiness.ReviewedCount,
			LockedCount = readiness.LockedCount,
			PendingCount = Math.Max(0, readiness.EmployeeCount - readiness.ReviewedCount - readiness.LockedCount),
			MissingAttendanceCount = readiness.MissingAttendanceCount,
			MissingSalaryStructureCount = readiness.MissingSalaryStructureCount,
			PolicyConfigurationIssueCount = readiness.PolicyConfigurationIssueCount,
			BlockingIssues = readiness.BlockingIssues,
			RecommendedActions = readiness.RecommendedActions
		};
	}
}
