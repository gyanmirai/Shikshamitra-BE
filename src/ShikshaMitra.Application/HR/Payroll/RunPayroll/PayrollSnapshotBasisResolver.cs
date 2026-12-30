using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using ShikshaMitra.Common;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.Services;
using ShikshaMitra.HR.Policies;
using Volo.Abp;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

public class PayrollSnapshotBasisResolver(
	HrPolicyResolver hrPolicyResolver,
	PayrollBasisPreviewResolver basisPreviewResolver,
	ILogger<PayrollSnapshotBasisResolver> logger) : ITransientDependency
{
	// A missing context here produces a setup row. Other policy failures abort the batch.
	internal async Task<Dictionary<Guid, PayrollEmployeeComputationContext>> ResolveAsync(
		string internalMonthYear, int year, int month, Guid? academicYearId, List<Employee> scopedEmployees,
		PayrollCorrectionInputs? correction)
	{
		using var policyReadBatch = hrPolicyResolver.BeginReadBatch(scopedEmployees);
		var calendarHolidays = new Dictionary<Guid, List<ShikshaMitra.HR.Calendar.Holidays.Holiday>>();
		var monthByPolicy = new Dictionary<(Guid Payroll, Guid Calendar), PayrollEmployeeComputationContext>();
		var loggedSetupIssues = new HashSet<string>();
		var payrollContextByEmployee = new Dictionary<Guid, PayrollEmployeeComputationContext>();
		var policyResolutionDate = PayrollRunRules.GetPayrollPolicyResolutionDate(year, month);
		foreach (var employee in scopedEmployees)
		{
			try
			{
				var resolvedPolicies = await hrPolicyResolver.ResolveAsync(
					employee.Id,
					policyResolutionDate,
					academicYearId);
				var calendarId = resolvedPolicies.PayrollWorkCalendarPolicy.Id;
				var key = (resolvedPolicies.PayrollPolicy.Id, calendarId);
				// Only the month basis and holidays are shared. Keep each person's own resolved assignment.
				if (correction is null && monthByPolicy.TryGetValue(key, out var shared))
				{
					payrollContextByEmployee[employee.Id] = shared with { ResolvedPolicies = resolvedPolicies };
					continue;
				}
				var holidayOverrides = resolvedPolicies.PayrollPolicy.GetHolidayOverrides();
				if (!calendarHolidays.TryGetValue(calendarId, out var workCalendarHolidays))
				{
					workCalendarHolidays = await basisPreviewResolver.GetIncludedWorkCalendarHolidaysAsync(calendarId, year, month);
					calendarHolidays[calendarId] = workCalendarHolidays;
				}
				var workingUnitsByDate = PayrollMonthCalendar.BuildWorkingUnitsByDate(
					year,
					month,
					workCalendarHolidays,
					resolvedPolicies.PayrollPolicy.SaturdayWorkPolicy,
					holidayOverrides,
					resolvedPolicies.PayrollWorkCalendarPolicy);
				var payrollPolicyIssueCodes = new List<string>();
				var basis = basisPreviewResolver.Resolve(
					resolvedPolicies.PayrollPolicy,
					year,
					month,
					workingUnitsByDate,
					payrollPolicyIssueCodes);
				if (correction?.Frozen is { } frozen)
					(basis, workingUnitsByDate) = ResolveFrozenBasis(frozen.Basis, employee);
				else if (correction is not null)
					basis = basis with { EmploymentEndDate = CorrectedLastDay(employee, PayrollRunRules.GetPayrollMonthEndDate(year, month)) };
				payrollContextByEmployee[employee.Id] = new PayrollEmployeeComputationContext(
					resolvedPolicies,
					workCalendarHolidays,
					workingUnitsByDate,
					basis,
					correction?.Frozen?.HolidayImpact ?? PayrollRunItemBuilder.BuildHolidayImpactJson(year, month, workCalendarHolidays, holidayOverrides),
					payrollPolicyIssueCodes);
				if (correction is null) monthByPolicy[key] = payrollContextByEmployee[employee.Id];
			}
			catch (BusinessException ex) when (PayrollRunRules.IsPayrollPolicySetupException(ex))
			{
				if (loggedSetupIssues.Add(ex.Code!))
					logger.LogWarning("Payroll preview setup issue in {Month}. ErrorCode={ErrorCode}", internalMonthYear, ex.Code);
			}
		}
		return payrollContextByEmployee;
	}

	private static (PayrollBasisDaysResult Basis, Dictionary<DateOnly, decimal> WorkingUnitsByDate) ResolveFrozenBasis(
		FrozenPayrollAttendanceBasis frozenBasis, Employee employee)
	{
		if (!frozenBasis.Days.Any(day => day.EmploymentEligible))
			throw FrozenPayrollAttendanceBasis.Invalid();
		var lastDay = frozenBasis.Days.Where(day => day.EmploymentEligible).Max(day => day.Date);
		lastDay = CorrectedLastDay(employee, lastDay);
		var workingUnitsByDate = frozenBasis.Days.ToDictionary(day => day.Date, day => day.MaximumPayableUnits);
		var basis = new PayrollBasisDaysResult(frozenBasis.BasisDays, frozenBasis.DayCalculationMode,
			frozenBasis.UsedDefaultDayCalculation, WorkingUnitsByDate: workingUnitsByDate)
		{
			EmploymentEndDate = lastDay
		};
		return (basis, workingUnitsByDate);
	}

	/// <summary>An exit entered after payment ends the corrected pay on the recorded last day, even before the month began.</summary>
	private static DateOnly CorrectedLastDay(Employee employee, DateOnly lastDay) =>
		employee.EmployeeStatusType is not (null or EmployeeStatusType.Active) && employee.StatusEffectiveDate is { } exit && exit < lastDay
			? exit : lastDay;
}

internal sealed record PayrollEmployeeComputationContext(
	HrResolvedPolicies ResolvedPolicies,
	IReadOnlyList<ShikshaMitra.HR.Calendar.Holidays.Holiday> WorkCalendarHolidays,
	Dictionary<DateOnly, decimal> WorkingUnitsByDate,
	PayrollBasisDaysResult Basis,
	string HolidayImpactJson,
	IReadOnlyList<string> PayrollPolicyIssueCodes);
