using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.SalarySlips;
using ShikshaMitra.HR.Payroll.Statutory;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Linq;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

/// <summary>Owns payroll scope, issued-row immutability and publication. Correction drafts never publish.</summary>
public class PayrollSnapshotRefresher(
	IEmployeeRepository employeeRepository,
	IAsyncQueryableExecuter queries,
	PayrollScopedEmployeeResolver scopedEmployeeResolver,
	ISalarySlipRepository salarySlipRepository,
	PayrollRunSnapshotStore snapshotStore,
	PayrollSnapshotCalculator calculator,
	SalaryTdsReviewer salaryTds) : ITransientDependency
{
	public async Task RefreshForEmployeeIdsAsync(
		string internalMonthYear,
		int year,
		int month,
		Guid? academicYearId,
		IReadOnlyCollection<Guid> employeeIds,
		bool preserveReviewedSnapshots,
		bool enforceUserScope = true)
	{
		var scopedEmployees = enforceUserScope
			? await scopedEmployeeResolver.ResolveScopedEmployeesByIdsAsync(
				year,
				month,
				employeeIds,
				includeUnknownStageEmployees: false)
			: await ResolvePayrollEmployeesByIdsAsync(year, month, employeeIds);

		await RefreshAsync(internalMonthYear, year, month, academicYearId, scopedEmployees, preserveReviewedSnapshots);
	}

	private async Task<List<Employee>> ResolvePayrollEmployeesByIdsAsync(
		int year,
		int month,
		IReadOnlyCollection<Guid> employeeIds)
	{
		var requestedSet = employeeIds.Distinct().ToHashSet();
		if (requestedSet.Count == 0)
		{
			return [];
		}

		var monthStart = DateOnly.FromDateTime(new DateTime(year, month, 1));
		var monthEnd = PayrollRunRules.GetPayrollMonthEndDate(year, month);
		var candidates = await queries.ToListAsync(PayrollScopedEmployeeResolver.FilterPayrollCandidates(
			(await employeeRepository.GetQueryableAsync()).Where(employee => requestedSet.Contains(employee.Id)), monthStart, monthEnd));

		return candidates
			.Where(employee => EmployeeLifecycleEligibility.IsEligibleForPayrollMonth(employee, monthStart, monthEnd))
			.OrderBy(employee => employee.EmployeeName)
			.ThenBy(employee => employee.EmployeeCode)
			.ToList();
	}

	public async Task RefreshAsync(
		string internalMonthYear,
		int year,
		int month,
		Guid? academicYearId,
		List<Employee> scopedEmployees,
		bool preserveReviewedSnapshots,
		Func<int, Task>? reportProgress = null,
		Func<Task>? beforePersist = null, PayrollPreviewRun? publishingRun = null)
	{
		if (scopedEmployees.Count == 0) return;

		var scopedIds = scopedEmployees.Select(x => x.Id).ToArray();
		var issued = await salarySlipRepository.GetIssuedSummariesAsync(internalMonthYear, scopedIds);
		var immutable = issued.Select(x => x.EmployeeId).ToHashSet();
		immutable.UnionWith(await snapshotStore.GetLockedEmployeeIdsAsync(internalMonthYear, scopedIds));
		var editable = scopedEmployees.Where(x => !immutable.Contains(x.Id)).ToList();
		if (editable.Count == 0) return;

		var result = await calculator.CalculateAsync(internalMonthYear, year, month, academicYearId, editable,
			reportProgress: reportProgress, immutableCount: scopedEmployees.Count - editable.Count);
		await salaryTds.AddIssuesAsync(result.Items, editable, year, month);
		if (beforePersist != null) await beforePersist();
		await snapshotStore.UpsertWithAttendanceBasisAsync(internalMonthYear, result.Items, preserveReviewedSnapshots,
			result.InputRevision, result.AttendanceEvidence, publishingRun);
	}

	internal async Task<RunPayrollItem> CalculateCorrectionAsync(Guid employeeId, string monthYear,
		Guid? academicYearId, IReadOnlyCollection<EmployeeAttendance> attendance,
		List<PayrollAdjustment> adjustments, FrozenCorrectionCalculation? frozen = null, CorrectionWithholdingBasis? withholding = null,
		string? originalSnapshotJson = null)
	{
		var (year, month, internalMonth) = PayrollRunRules.ParseMonth(monthYear);
		if (employeeId == Guid.Empty || attendance == null ||
			attendance.Any(x => x == null || x.EmployeeId != employeeId ||
				x.AttendanceDate.Year != year || x.AttendanceDate.Month != month || !Enum.IsDefined(x.StatusType)) ||
			attendance.Select(x => x.AttendanceDate).Distinct().Count() != attendance.Count ||
			adjustments.Any(x => x.EmployeeId != employeeId || x.MonthYear != internalMonth))
			throw new BusinessException(HRErrorCodes.PayslipConflict);
		// An issued payslip can need correction after an exit is recorded for an earlier month, so month eligibility does not apply.
		var scoped = await queries.ToListAsync((await scopedEmployeeResolver.GetScopedEmployeeQueryAsync(includeUnknownStageEmployees: false))
			.Where(employee => employee.Id == employeeId));
		if (scoped.Count != 1) throw new BusinessException(HRErrorCodes.PayrollPreviewNotFound);
		if (attendance.Any(x => x.TenantId != scoped[0].TenantId) || adjustments.Any(x => x.TenantId != scoped[0].TenantId)) throw new BusinessException(HRErrorCodes.PayslipConflict);
		if (frozen is null)
			foreach (var day in attendance) PayslipCorrectionAttendanceRules.EnsureValidPunches(day);
		var correction = new PayrollCorrectionInputs(employeeId, attendance, adjustments, frozen, originalSnapshotJson);
		var calculation = await calculator.CalculateAsync(internalMonth, year, month, academicYearId, scoped, correction);
		var result = calculation.Items.Single();
		if (withholding?.RequiresReview(result) == true)
			await salaryTds.AddIssuesAsync(calculation.Items, scoped, year, month);
		result.PayrollAttendanceSource = "payslip_correction";
		return result;
	}
}

internal sealed record PayrollCorrectionInputs(Guid EmployeeId, IReadOnlyCollection<EmployeeAttendance> Attendance,
	List<PayrollAdjustment> Adjustments, FrozenCorrectionCalculation? Frozen, string? OriginalSnapshotJson = null)
{
	// An issued earning keeps the source month's classification. New corrections still use the effective catalogue.
	internal void RestoreWageTreatments(Dictionary<Guid, StatutoryWageTreatment> treatments)
	{
		if (OriginalSnapshotJson == null) return;
		using var source = JsonDocument.Parse(OriginalSnapshotJson);
		var earnings = source.RootElement.GetProperty(nameof(PayrollRunItemSnapshot.EarningComponentsJson)).GetString();
		var restored = new Dictionary<Guid, StatutoryWageTreatment>();
		foreach (var line in JsonSerializer.Deserialize<List<RunPayrollComponentItem>>(earnings!) ?? [])
		{
			if (line.ClassificationVersion == null || line.WageTreatment == null) continue;
			var id = line.ComponentId ?? line.SourceLineId;
			if (id is null || id == Guid.Empty || !Enum.TryParse<StatutoryWageTreatment>(line.WageTreatment, out var treatment) ||
				!Enum.IsDefined(treatment) || (restored.TryGetValue(id.Value, out var previous) && previous != treatment))
				throw new BusinessException(HRErrorCodes.PayslipConflict);
			restored[id.Value] = treatment;
		}
		foreach (var entry in restored) treatments[entry.Key] = entry.Value;
	}
}

internal sealed record FrozenCorrectionCalculation(FrozenPayrollAttendanceBasis Basis, FrozenAttendanceCandidate Candidate, string? HolidayImpact);
