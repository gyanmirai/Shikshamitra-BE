using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Employees.Payroll;
using ShikshaMitra.HR.Payroll.SalarySlips;
using ShikshaMitra.HR.Payroll.Services;
using ShikshaMitra.HR.WorkShifts;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

public class PayrollSnapshotInputsReader(
	PayrollCalendarResolver payrollCalendarResolver,
	ISalarySlipRepository salarySlipRepository,
	PayrollSnapshotRefreshLookupReader lookupReader,
	IEmployeePayrollDetailsRepository payrollDetailsRepository,
	EmployeeShiftResolver shiftResolver,
	PayrollCompensationInputsReader compensationReader,
	PayrollAdjustmentReader adjustmentReader) : ITransientDependency
{
	internal async Task<PayrollComputationInputs> ReadAsync(string internalMonthYear, int year, int month,
		Guid? academicYearId, List<Employee> scopedEmployees, PayrollCorrectionInputs? correction)
	{
		var calendar = await payrollCalendarResolver.ResolveAsync(year, month, academicYearId);
		var employeeIds = scopedEmployees.Select(e => e.Id).ToList();
		var frozen = correction?.Frozen;
		var previousMonthNetPayByEmployee = (await salarySlipRepository.GetIssuedSummariesAsync(
			PayrollRunRules.GetPreviousMonth(internalMonthYear), employeeIds))
			.GroupBy(x => x.EmployeeId)
			.ToDictionary(g => g.Key, g => (decimal?) g.OrderByDescending(x => x.ProcessedDate).First().NetSalary);
		var reviewByEmployee = await lookupReader.GetReviewsByEmployeeAsync(internalMonthYear, employeeIds);
		var startDate = DateOnly.FromDateTime(new DateTime(year, month, 1));
		var endDate = DateOnly.FromDateTime(new DateTime(year, month, DateTime.DaysInMonth(year, month)));
		var attendanceByEmployee = await lookupReader.GetAttendanceRecordsAsync(employeeIds, startDate, endDate);
		if (correction is not null)
		{
			// A correction changes times and statuses, not why the person was at work on their holiday.
			var recorded = attendanceByEmployee.GetValueOrDefault(correction.EmployeeId)?
				.Where(day => day.IsHolidayWork).ToDictionary(day => day.AttendanceDate, day => day.HolidayWorkReason) ?? [];
			var corrected = correction.Attendance.ToList();
			foreach (var day in corrected) day.HolidayWorkReason = recorded.GetValueOrDefault(day.AttendanceDate);
			attendanceByEmployee[correction.EmployeeId] = corrected;
		}
		foreach (var employee in scopedEmployees)
		{
			if (frozen is null && attendanceByEmployee.TryGetValue(employee.Id, out var attendance))
				attendance.RemoveAll(day => !EmployeeLifecycleEligibility.IsAttendanceEligibleOnDate(
					employee.EmployeeStatusType, employee.StatusEffectiveDate, employee.StatusLastChangedAt, day.AttendanceDate));
		}
		var payrollDetailsByEmployee = await payrollDetailsRepository.GetByEmployeeIdsAsync(employeeIds);
		var shiftsById = frozen is null ? await GetShiftsByIdAsync(scopedEmployees, year, month) : new()
		{
			[frozen.Basis.EmployeeId] = new EmployeeWorkSchedule(frozen.Basis.Days
				.Where(day => day.ShiftStart.HasValue && day.ShiftEnd > day.ShiftStart)
				.Select(day => new EmployeeShiftAssignment(frozen.Basis.EmployeeId, frozen.Basis.EmployeeId,
					new EmployeeWorkShift(frozen.Basis.EmployeeId, frozen.Basis.TenantId, "Recorded shift", day.ShiftStart!.Value, day.ShiftEnd!.Value),
					day.Date, day.Date.AddDays(1))).ToList())
		};
		var compensation = await compensationReader.ReadAsync(internalMonthYear, year, month, employeeIds, correction is not null);
		// A correction calculates its own proposed lines. The month's original adjustments stay as they were issued.
		var adjustmentsByEmployee = correction is not null
			? new Dictionary<Guid, List<PayrollAdjustment>> { [correction.EmployeeId] = correction.Adjustments }
			: await adjustmentReader.GetByEmployeeAsync(internalMonthYear, employeeIds);
		return new PayrollComputationInputs(calendar, compensation, previousMonthNetPayByEmployee, reviewByEmployee,
			attendanceByEmployee, payrollDetailsByEmployee, shiftsById, adjustmentsByEmployee);
	}

	private async Task<Dictionary<Guid, EmployeeWorkSchedule>> GetShiftsByIdAsync(IEnumerable<Employee> employees, int year, int month)
	{
		var from = new DateOnly(year, month, 1);
		var rows = await shiftResolver.LoadAsync(employees.Select(x => x.Id), from, from.AddMonths(1).AddDays(-1));
		return rows.GroupBy(x => x.EmployeeId).ToDictionary(x => x.Key, x => new EmployeeWorkSchedule(x.ToList()));
	}
}

internal sealed record PayrollComputationInputs(
	PayrollCalendarResolution Calendar,
	PayrollCompensationInputs Compensation,
	IReadOnlyDictionary<Guid, decimal?> PreviousMonthNetPayByEmployee,
	IReadOnlyDictionary<Guid, PayrollRunReview> ReviewByEmployee,
	Dictionary<Guid, List<EmployeeAttendance>> AttendanceByEmployee,
	IReadOnlyDictionary<Guid, EmployeePayrollDetails> PayrollDetailsByEmployee,
	Dictionary<Guid, EmployeeWorkSchedule> ShiftsById,
	IReadOnlyDictionary<Guid, List<PayrollAdjustment>> AdjustmentsByEmployee);
