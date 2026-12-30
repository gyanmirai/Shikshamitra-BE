using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.SalarySlips;
using Volo.Abp.Data;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

/// <summary>Counts a payroll month by the register's rules, without reading any salary amount.</summary>
public class PayrollCycleReader(
	PayrollMonthCoverageReader coverage,
	IRepository<PayrollPreviewRun, Guid> runs,
	IRepository<PayrollPreviewEmployee, Guid> employees,
	IRepository<PayrollRunReview, Guid> runReviews,
	IRepository<PayrollEmployeeClaim, Guid> claims,
	IRepository<PayrollSubmission, Guid> submissions,
	IPayrollInputRevisionStore revisions,
	IAsyncQueryableExecuter queries) : ITransientDependency
{
	/// <param name="staff">The caller's payroll staff, already limited to their school and assigned scope.</param>
	/// <param name="anyAcademicYear">Uses the latest run of the month when the caller has no selected year.</param>
	/// <param name="settlement">Optional scoped settlement snapshot shared by the overview counts and amounts.</param>
	/// <param name="eligible">The staff paid in the month, when the caller has already read the same staff.</param>
	internal async Task<PayrollCycle> ReadAsync(
		IQueryable<Employee> staff, string month, Guid? academicYearId, bool anyAcademicYear = false, List<Guid>? eligible = null,
		PayrollSettlementSummary? settlement = null)
	{
		var (year, number, _) = PayrollRunRules.ParseMonth(month);
		eligible ??= await PayrollScopedEmployeeResolver.ReadEligibleIdsAsync(staff, year, number, queries);
		var fingerprint = PayrollPreviewRunAppService.ScopeFingerprint(eligible);
		var scopedRuns = (await runs.GetQueryableAsync())
			.Where(x => x.Month == month && x.ScopeFingerprint == fingerprint && (anyAcademicYear || x.AcademicYearId == academicYearId))
			.OrderByDescending(x => x.CreatedAtUtc).ThenByDescending(x => x.Id);
		var latest = await ReadFirstAsync(scopedRuns);
		var working = latest is null or { Status: "SUCCEEDED" } ? latest
			: await ReadFirstAsync(scopedRuns.Where(x => x.Status == "SUCCEEDED"));

		var issuedSlips = await coverage.GetIssuedAsync(month, staff);
		settlement ??= await coverage.ReadSettlementAsync(month, staff, includeAmounts: false);
		var rows = working is null ? [] : await ReadWorkingRowsAsync(working.Id, month, staff, issuedSlips);
		var isCurrent = working is { HasCurrentVersion: true } &&
			working.InputRevision == await revisions.ReadMonthAsync(month);

		var staffCount = eligible.Union(settlement.Employees).Count();
		var calculated = rows.Sum(x => x.StaffCount);
		var submitted = rows.Where(x => x.Submitted).Sum(x => x.StaffCount);
		var reviewed = rows.Where(x => !x.Submitted && x.Reviewed).Sum(x => x.StaffCount);
		var blocking = rows.SelectMany(x => x.IssueCodes.Distinct(), (row, code) => (Code: code, row.StaffCount))
			.Where(x => PayrollLockPreconditionGuard.IsBlockingLockIssue(x.Code))
			.GroupBy(x => x.Code).Select(group => new PayrollIssueCountDto(group.Key, group.Sum(x => x.StaffCount)))
			.OrderByDescending(x => x.Count).ThenBy(x => x.Code, StringComparer.Ordinal).ToList();
		return new(working?.Id, new PayrollCycleDto
		{
			StaffCount = staffCount,
			NotCalculated = staffCount - settlement.Employees.Count - calculated,
			ToReview = calculated - submitted - reviewed,
			Reviewed = reviewed,
			Submitted = submitted,
			Issued = settlement.Employees.Count - settlement.Paid - settlement.UnderReview,
			Paid = settlement.Paid,
			UnderReview = settlement.UnderReview,
			BlockedCount = rows.Where(x => x.IssueCodes.Any(PayrollLockPreconditionGuard.IsBlockingLockIssue)).Sum(x => x.StaffCount),
			MissingAttendanceCount = CountWithAny(rows, IssueCodes.NoAttendance, IssueCodes.PayrollDayCoverageRequired),
			MissingSalaryStructureCount = CountWithAny(rows, IssueCodes.MissingSalaryStructure),
			PolicyConfigurationIssueCount = CountWithAny(rows, IssueCodes.EsiPolicyRequired,
				IssueCodes.PayrollPolicyConfiguration, IssueCodes.AttendanceSalaryDeductionConfiguration),
			BlockingIssues = blocking,
			RunState = ReadState(latest, isCurrent),
			// Npgsql returns stored instants in the server's local time, so the kind must not be overwritten.
			LastCalculatedAt = working?.CompletedAtUtc is { } completed ? new DateTimeOffset(completed).ToUniversalTime() : null
		});
	}

	private Task<CycleRun?> ReadFirstAsync(IQueryable<PayrollPreviewRun> scopedRuns) =>
		queries.FirstOrDefaultAsync<CycleRun?>(scopedRuns.Select(x =>
			new CycleRun(x.Id, x.Status, x.InputRevision, x.CompletedAtUtc, x.ExtraProperties)));

	/// <summary>Calculated staff without an issued payslip, as listed in the register.</summary>
	private async Task<List<CycleRow>> ReadWorkingRowsAsync(
		Guid runId, string month, IQueryable<Employee> staff, IQueryable<SalarySlip> issuedSlips)
	{
		var reviews = (await runReviews.GetQueryableAsync()).Where(x => x.PreviewRunId == runId);
		var batches = await submissions.GetQueryableAsync();
		// A section review still leaves the month to be submitted, so its claim does not count as submitted.
		var submitted = (await claims.GetQueryableAsync()).Where(claim => claim.Month == month && claim.SubmissionId.HasValue &&
			batches.Any(batch => batch.Id == claim.SubmissionId && batch.StageId == null));
		var scoped = staff.Select(x => x.Id);
		var issued = issuedSlips.Select(x => x.EmployeeId);
		var working = (await employees.GetQueryableAsync()).Where(x =>
			x.RunId == runId && scoped.Contains(x.EmployeeId) && !issued.Contains(x.EmployeeId));
		// Only counts are needed, so staff at the same step with the same issues arrive as one row.
		return await queries.ToListAsync(working
			.Select(x => new
			{
				x.RegisterIssueCodes,
				Reviewed = reviews.Any(review => review.EmployeeId == x.EmployeeId),
				Submitted = submitted.Any(claim => claim.EmployeeId == x.EmployeeId)
			})
			.GroupBy(x => new { x.RegisterIssueCodes, x.Reviewed, x.Submitted })
			.Select(rows => new CycleRow(rows.Key.RegisterIssueCodes, rows.Key.Reviewed, rows.Key.Submitted, rows.Count())));
	}

	private static int CountWithAny(List<CycleRow> rows, params string[] codes) =>
		rows.Where(row => row.IssueCodes.Any(code => Enumerable.Contains(codes, code))).Sum(row => row.StaffCount);

	private static PayrollCycleRunState ReadState(CycleRun? latest, bool isCurrent) => latest switch
	{
		null => PayrollCycleRunState.NotStarted,
		{ Status: "QUEUED" or "RUNNING", HasCurrentVersion: true } => PayrollCycleRunState.Calculating,
		{ Status: "FAILED" } => PayrollCycleRunState.Failed,
		_ => isCurrent ? PayrollCycleRunState.Current : PayrollCycleRunState.OutOfDate
	};

	private sealed record CycleRow(string[] IssueCodes, bool Reviewed, bool Submitted, int StaffCount);

	private sealed record CycleRun(
		Guid Id, string Status, Guid InputRevision, DateTime? CompletedAtUtc, ExtraPropertyDictionary ExtraProperties)
	{
		public bool HasCurrentVersion => PayrollPreviewRun.CurrentCalculationVersion == Convert.ToInt32(
			ExtraProperties.GetValueOrDefault(PayrollPreviewRun.CalculationVersionProperty), CultureInfo.InvariantCulture);
	}
}

internal sealed record PayrollCycle(Guid? WorkingRunId, PayrollCycleDto Counts);
