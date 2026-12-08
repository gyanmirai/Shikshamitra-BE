using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Employees.Payroll;
using ShikshaMitra.HR.Payroll.SalarySlips;
using ShikshaMitra.HR.Payroll.Services;
using ShikshaMitra.HR.Payroll.Settings;
using ShikshaMitra.HR.Payroll.Statutory;
using ShikshaMitra.HR.WorkShifts;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

public partial class PayrollSnapshotRefresher
{
	private async Task<PayrollComputationInputs> LoadComputationInputsAsync(
		string internalMonthYear, int year, int month, Guid? academicYearId, List<Employee> scopedEmployees,
		Guid? correctionEmployeeId, IReadOnlyCollection<EmployeeAttendance>? correctionAttendance)
	{
		var calendar = await payrollCalendarResolver.ResolveAsync(year, month, academicYearId);
		var payrollMonth = new DateTime(year, month, 1);
		var pfCoverage = await pfEligibilityResolver.GetCoverageAsync(payrollMonth);
		var pfHandledExternally = pfCoverage?.IsHandledExternally == true;
		var employeeIds = scopedEmployees.Select(e => e.Id).ToList();
		var applicationProfiles = (await statutoryProfiles.ResolveAsync(new DateTime(year, month, 1), employeeIds)).ToDictionary(x => x.Key, x => x.Value);
		var previousMonthNetPayByEmployee = (await salarySlipRepository.GetByMonthAsync(PayrollRunRules.GetPreviousMonth(internalMonthYear)))
			.Where(x => x.Status is SalarySlipStatus.Finalized or SalarySlipStatus.Paid)
			.GroupBy(x => x.EmployeeId)
			.ToDictionary(g => g.Key, g => (decimal?) g.OrderByDescending(x => x.ProcessedDate).First().NetSalary);
		var reviewByEmployee = await lookupReader.GetReviewsByEmployeeAsync(internalMonthYear);
		var startDate = DateOnly.FromDateTime(new DateTime(year, month, 1));
		var endDate = DateOnly.FromDateTime(new DateTime(year, month, DateTime.DaysInMonth(year, month)));
		var attendanceByEmployee = await lookupReader.GetAttendanceRecordsAsync(employeeIds, startDate, endDate);
		if (correctionEmployeeId.HasValue)
			attendanceByEmployee[correctionEmployeeId.Value] = correctionAttendance!.ToList();
		// A retroactive exit can leave recorded attendance after employment eligibility ends.
		// Filter calculation inputs while retaining source records and immutable issued payroll.
		foreach (var employee in scopedEmployees)
		{
			if (attendanceByEmployee.TryGetValue(employee.Id, out var attendance))
				attendance.RemoveAll(day => !EmployeeLifecycleEligibility.IsAttendanceEligibleOnDate(
					employee.EmployeeStatusType, employee.StatusEffectiveDate, employee.StatusLastChangedAt, day.AttendanceDate));
		}
		var payrollDetailsByEmployee = await payrollDetailsRepository.GetByEmployeeIdsAsync(employeeIds);
		var componentsByEmployee = await payrollComponentRepository.GetByEmployeeIdsAsync(employeeIds);
		var shiftsById = await GetShiftsByIdAsync(scopedEmployees, year, month);
		var resolvedComponentsByEmployee = await componentVersionResolver.ResolveByEmployeeAsync(
			componentsByEmployee,
			internalMonthYear);
		var compensationByEmployee = await compensationRevisionResolver.ResolveAsync(
			employeeIds,
			year,
			month,
			resolvedComponentsByEmployee);
		foreach (var (employeeId, resolution) in compensationByEmployee)
			if (resolution.Revision.EsiManagementMode == Statutory.EsiManagement.External && applicationProfiles.TryGetValue(employeeId, out var profile))
				applicationProfiles[employeeId] = profile with { ApplyEsic = false, EsicDisabledReason = resolution.Revision.EsiExternalReason };
		var compensationComponentsByEmployee = compensationByEmployee.Values
			.SelectMany(x => x.Components)
			.ToLookup(x => x.EmployeeId);
		var adjustmentsByEmployee = await adjustmentReader.GetByEmployeeAsync(internalMonthYear, employeeIds);
		var statutoryEffectiveDate = new DateTime(year, month, 1);
		var professionalTaxSlabs = await professionalTaxRepository.GetListAsync(x =>
			x.IsActive &&
			x.JurisdictionCode == "IN-GJ" &&
			x.EffectiveFrom <= statutoryEffectiveDate &&
			(!x.EffectiveTo.HasValue || x.EffectiveTo.Value >= statutoryEffectiveDate));
		var esiConfiguration = await esiConfigurationResolver.ResolveAsync(new DateTime(year, month, 1));
		var esiContexts = await esiContextResolver.ResolveAsync(
			year,
			month,
			employeeIds,
			compensationComponentsByEmployee, compensationByEmployee);
		await esiCompensation.RecalculateAsync(compensationByEmployee, esiContexts, applicationProfiles, payrollMonth, pfHandledExternally);
		return new PayrollComputationInputs(calendar, pfCoverage, pfHandledExternally, applicationProfiles,
			previousMonthNetPayByEmployee, reviewByEmployee, attendanceByEmployee, payrollDetailsByEmployee, shiftsById,
			compensationByEmployee, adjustmentsByEmployee, professionalTaxSlabs, esiConfiguration?.Id, esiContexts);
	}

	private sealed record PayrollComputationInputs(
		PayrollCalendarResolution Calendar,
		PfCoverageConfiguration? PfCoverage,
		bool PfHandledExternally,
		IReadOnlyDictionary<Guid, PayrollStatutoryProfile> ApplicationProfiles,
		IReadOnlyDictionary<Guid, decimal?> PreviousMonthNetPayByEmployee,
		IReadOnlyDictionary<Guid, PayrollRunReview> ReviewByEmployee,
		Dictionary<Guid, List<EmployeeAttendance>> AttendanceByEmployee,
		IReadOnlyDictionary<Guid, EmployeePayrollDetails> PayrollDetailsByEmployee,
		Dictionary<Guid, EmployeeWorkSchedule> ShiftsById,
		IReadOnlyDictionary<Guid, PayrollCompensationRevisionResolution> CompensationByEmployee,
		Dictionary<Guid, List<PayrollAdjustment>> AdjustmentsByEmployee,
		IReadOnlyList<ProfessionalTax> ProfessionalTaxSlabs,
		Guid? EsiConfigurationId,
		IReadOnlyDictionary<Guid, PayrollEsiStatutoryContext> EsiContexts);
}
