using ShikshaMitra.HR.WorkShifts;
using Microsoft.Extensions.Logging;
using ShikshaMitra.Common;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Employees.Payroll;
using ShikshaMitra.HR.Payroll.Compensation;
using ShikshaMitra.HR.Payroll.Services;
using ShikshaMitra.HR.Payroll.SalarySlips;
using ShikshaMitra.HR.Payroll.Settings;
using ShikshaMitra.HR.Payroll.Statutory;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.TenantSettings;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

public partial class PayrollSnapshotRefresher(
	IEmployeeRepository employeeRepository,
	IEmployeePayrollDetailsRepository payrollDetailsRepository,
	IEmployeePayrollComponentRepository payrollComponentRepository,
	EmployeeShiftResolver shiftResolver,
	ISalarySlipRepository salarySlipRepository,
	HrPolicyResolver hrPolicyResolver,
	PayrollCalendarResolver payrollCalendarResolver,
	PayrollApprovedLeaveResolver payrollApprovedLeaveResolver,
	PayrollComponentVersionResolver componentVersionResolver,
	PayrollAdjustmentReader adjustmentReader,
	PayrollLateArrivalDeductionAdjustmentService lateArrivalDeductionAdjustmentService,
	PayrollScopedEmployeeResolver scopedEmployeeResolver,
	PayrollRunSnapshotStore snapshotStore,
	PayrollAttendanceBasisCapture attendanceBasisCapture,
	IPayrollInputRevisionStore inputRevisions,
	IAsyncQueryableExecuter queries,
	PayrollBasisPreviewResolver basisPreviewResolver,
	PayrollSnapshotRefreshLookupReader lookupReader,
	PayrollProvidentFundComponentBuilder providentFundComponentBuilder,
	PayrollCompensationRevisionResolver compensationRevisionResolver,
	PayrollEsiContextResolver esiContextResolver,
	EsiPayrollConfigurationResolver esiConfigurationResolver,
	IProfessionalTaxRepository professionalTaxRepository,
	IRepository<PayslipCorrection, Guid> payslipCorrections,
	RehirePayOverlapService rehirePay, ILogger<PayrollSnapshotRefresher> logger, PfEligibilityResolver pfEligibilityResolver, EmployeeStatutoryProfileResolver statutoryProfiles, PayrollEsiPolicyCompensationRecalculator esiCompensation, SalaryTdsReviewer salaryTds)
	: ITransientDependency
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
		var joinedEndExclusive = monthEnd.ToDateTime(TimeOnly.MinValue).AddDays(1);
		var candidates = await employeeRepository.GetListAsync(employee =>
			requestedSet.Contains(employee.Id) &&
			((employee.DateOfJoining.HasValue && employee.DateOfJoining.Value <= monthEnd) ||
			 (!employee.DateOfJoining.HasValue && employee.CreationTime < joinedEndExclusive)) &&
			((!employee.EmployeeStatusType.HasValue) ||
			 employee.EmployeeStatusType == EmployeeStatusType.Active ||
			 (employee.EmployeeStatusType != EmployeeStatusType.Active &&
			  ((employee.StatusEffectiveDate.HasValue &&
				employee.StatusEffectiveDate.Value >= monthStart) ||
			   (!employee.StatusEffectiveDate.HasValue &&
				employee.StatusLastChangedAt.HasValue)))));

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
		await ComputeAsync(internalMonthYear, year, month, academicYearId, scopedEmployees,
			preserveReviewedSnapshots, reportProgress, beforePersist, publishingRun: publishingRun);
	}

	internal async Task<RunPayrollItem> CalculateCorrectionAsync(Guid employeeId, string monthYear,
		Guid? academicYearId, IReadOnlyCollection<EmployeeAttendance> attendance,
		FrozenCorrectionCalculation? frozen = null)
	{
		var (year, month, internalMonth) = PayrollRunRules.ParseMonth(monthYear);
		if (employeeId == Guid.Empty || attendance == null ||
			attendance.Any(x => x == null || x.EmployeeId != employeeId ||
				x.AttendanceDate.Year != year || x.AttendanceDate.Month != month || !Enum.IsDefined(x.StatusType)) ||
			attendance.Select(x => x.AttendanceDate).Distinct().Count() != attendance.Count)
			throw new BusinessException(HRErrorCodes.PayslipConflict);
		// An issued payslip can need correction after an exit is recorded for an earlier month, so month eligibility does not apply.
		var scoped = await queries.ToListAsync((await scopedEmployeeResolver.GetScopedEmployeeQueryAsync(includeUnknownStageEmployees: false))
			.Where(employee => employee.Id == employeeId));
		if (scoped.Count != 1) throw new BusinessException(HRErrorCodes.PayrollPreviewNotFound);
		if (attendance.Any(x => x.TenantId != scoped[0].TenantId)) throw new BusinessException(HRErrorCodes.PayslipConflict);
		if (frozen is null)
			foreach (var day in attendance) PayslipCorrectionAttendanceRules.EnsureValidPunches(day);
		var items = await ComputeAsync(internalMonth, year, month, academicYearId, scoped, false,
			correctionEmployeeId: employeeId, correctionAttendance: attendance, frozen: frozen);
		var result = items.Single();
		result.PayrollAttendanceSource = "payslip_correction";
		return result;
	}

	private static List<EmployeePayrollComponent> GetResolvedComponents(
		ILookup<Guid, EmployeePayrollComponent> resolvedComponentsByEmployee,
		Guid employeeId,
		int year,
		int month) =>
		PayrollComponentMonthScope.FilterForMonth(resolvedComponentsByEmployee[employeeId], year, month);

	private async Task<List<EmployeePayrollComponent>> GetPayrollComponentsAsync(
		IReadOnlyDictionary<Guid, PayrollCompensationRevisionResolution> compensationByEmployee,
		Guid employeeId,
		int year,
		int month,
		bool pfHandledExternally)
	{
		var resolution = compensationByEmployee.GetValueOrDefault(employeeId);
		var components = resolution?.Components.ToList() ?? [];
		return await providentFundComponentBuilder.AddProvidentFundDeductionAsync(
			employeeId,
			pfHandledExternally ? null : resolution?.Revision.PfRuleId,
			components,
			year,
			month);
	}

	private async Task<Dictionary<Guid, EmployeeWorkSchedule>> GetShiftsByIdAsync(IEnumerable<Employee> employees, int year, int month)
	{
		var from = new DateOnly(year, month, 1);
		var rows = await shiftResolver.LoadAsync(employees.Select(x => x.Id), from, from.AddMonths(1).AddDays(-1));
		return rows.GroupBy(x => x.EmployeeId).ToDictionary(x => x.Key, x => new EmployeeWorkSchedule(x.ToList()));
	}

	private static EmployeeWorkSchedule? ResolveShift(
		Employee employee,
		IReadOnlyDictionary<Guid, EmployeeWorkSchedule> shiftsById)
	{
		return shiftsById.GetValueOrDefault(employee.Id);
	}

	private sealed record PayrollEmployeeComputationContext(
		HrResolvedPolicies ResolvedPolicies,
		IReadOnlyList<ShikshaMitra.HR.Calendar.Holidays.Holiday> WorkCalendarHolidays,
		Dictionary<DateOnly, decimal> WorkingUnitsByDate,
		PayrollBasisDaysResult Basis,
		string HolidayImpactJson,
		IReadOnlyList<string> PayrollPolicyIssueCodes);
}

internal sealed record FrozenCorrectionCalculation(FrozenPayrollAttendanceBasis Basis, FrozenAttendanceCandidate Candidate, string? HolidayImpact);
