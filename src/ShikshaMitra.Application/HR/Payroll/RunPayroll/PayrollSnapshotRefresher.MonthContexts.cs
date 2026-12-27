using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.SalarySlips;
using ShikshaMitra.HR.Payroll.Services;
using Volo.Abp;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

public partial class PayrollSnapshotRefresher
{
	private async Task<Dictionary<Guid, PayrollEmployeeComputationContext>> ResolveEmployeeContextsAsync(
		string internalMonthYear, int year, int month, List<Employee> scopedEmployees, PayrollComputationInputs inputs,
		Guid? correctionEmployeeId, FrozenCorrectionCalculation? frozen, HashSet<Guid> finalizedEmployeeIds,
		List<RunPayrollItem> computedItems)
	{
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
					inputs.Calendar.AcademicYearId);
				var calendarId = resolvedPolicies.PayrollWorkCalendarPolicy.Id;
				var key = (resolvedPolicies.PayrollPolicy.Id, calendarId);
				// Only the month basis and holidays are shared. Keep each person's own resolved assignment.
				if (!correctionEmployeeId.HasValue && monthByPolicy.TryGetValue(key, out var shared))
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
				if (frozen is not null)
					(basis, workingUnitsByDate) = ResolveFrozenBasis(frozen.Basis, employee);
				else if (correctionEmployeeId.HasValue)
					basis = basis with { EmploymentEndDate = CorrectedLastDay(employee, PayrollRunRules.GetPayrollMonthEndDate(year, month)) };
				payrollContextByEmployee[employee.Id] = new PayrollEmployeeComputationContext(
					resolvedPolicies,
					workCalendarHolidays,
					workingUnitsByDate,
					basis,
					frozen?.HolidayImpact ?? PayrollRunItemBuilder.BuildHolidayImpactJson(year, month, workCalendarHolidays, holidayOverrides),
					payrollPolicyIssueCodes);
				if (!correctionEmployeeId.HasValue) monthByPolicy[key] = payrollContextByEmployee[employee.Id];
			}
			catch (BusinessException ex) when (PayrollRunRules.IsPayrollPolicySetupException(ex))
			{
				if (loggedSetupIssues.Add(ex.Code!))
					logger.LogWarning("Payroll preview setup issue in {Month}. ErrorCode={ErrorCode}", internalMonthYear, ex.Code);
				computedItems.Add(await BuildPayrollSetupIssueItemAsync(
					employee, inputs, year, month, correctionEmployeeId, finalizedEmployeeIds));
			}
		}

		return payrollContextByEmployee;
	}
}
