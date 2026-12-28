using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using ShikshaMitra.HR.Payroll.Services;
using ShikshaMitra.HR.Policies;
using Volo.Abp;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

/// <summary>Reads what one day of salary is worth under the payroll policy of a month.</summary>
public class PayrollDayPriceReader(
	HrPolicyResolver policies,
	PayrollCalendarResolver calendars,
	PayrollCompensationRevisionResolver compensation,
	PayrollBasisPreviewResolver basisResolver) : ITransientDependency
{
	/// <returns>Null when salary or payroll setup is missing for the month.</returns>
	internal async Task<PayrollDayPrice?> ReadAsync(Guid employeeId, int year, int month)
	{
		try
		{
			var calendar = await calendars.ResolveAsync(year, month);
			var resolved = await policies.ResolveAsync(employeeId,
				PayrollRunRules.GetPayrollPolicyResolutionDate(year, month), calendar.AcademicYearId);
			var basisDays = await ReadBasisDaysAsync(resolved, year, month);
			var gross = (await compensation.ResolveGrossAsync([employeeId], year, month)).GetValueOrDefault(employeeId);
			return basisDays > 0m && gross > 0m ? new PayrollDayPrice(gross, basisDays) : null;
		}
		catch (BusinessException error) when (PayrollRunRules.IsPayrollPolicySetupException(error))
		{
			return null;
		}
	}

	internal async Task<decimal> ReadBasisDaysAsync(HrResolvedPolicies resolved, int year, int month)
	{
		var holidays = await basisResolver.GetIncludedWorkCalendarHolidaysAsync(resolved.PayrollWorkCalendarPolicy.Id, year, month);
		var workingUnitsByDate = PayrollMonthCalendar.BuildWorkingUnitsByDate(
			year, month, holidays, resolved.PayrollPolicy.SaturdayWorkPolicy,
			resolved.PayrollPolicy.GetHolidayOverrides(), resolved.PayrollWorkCalendarPolicy);
		var issues = new List<string>();
		var basis = basisResolver.Resolve(resolved.PayrollPolicy, year, month, workingUnitsByDate, issues);
		return issues.Count == 0 ? basis.BasisDays : 0m;
	}
}
