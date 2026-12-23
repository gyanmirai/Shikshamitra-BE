using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.SalarySlips;
using ShikshaMitra.HR.Payroll.Services;
using Volo.Abp;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

public partial class PayrollSnapshotRefresher
{
	private async Task<RunPayrollItem> BuildPayrollSetupIssueItemAsync(
		Employee employee, PayrollComputationInputs inputs, int year, int month, Guid? correctionEmployeeId,
		HashSet<Guid> finalizedEmployeeIds)
	{
		var payrollDetails = inputs.PayrollDetailsByEmployee.GetValueOrDefault(employee.Id);
		var payrollComponents = await GetPayrollComponentsAsync(
			inputs.CompensationByEmployee, employee.Id, year, month, inputs.PfHandledExternally);
		var revision = inputs.CompensationByEmployee.GetValueOrDefault(employee.Id)?.Revision;
		var pfRule = await providentFundComponentBuilder.ResolveRuleAsync(
			inputs.PfHandledExternally ? null : revision?.PfRuleId,
			employee.Id,
			year,
			month);
		return PayrollRunItemBuilder.BuildPayrollSetupIssueItem(
			employee,
			inputs.AttendanceByEmployee.GetValueOrDefault(employee.Id) ?? new List<EmployeeAttendance>(),
			payrollDetails,
			payrollComponents,
			inputs.AdjustmentsByEmployee.GetValueOrDefault(employee.Id) ?? new List<PayrollAdjustment>(),
			year,
			month,
			!correctionEmployeeId.HasValue && finalizedEmployeeIds.Contains(employee.Id),
			correctionEmployeeId.HasValue ? null : inputs.ReviewByEmployee.GetValueOrDefault(employee.Id),
			inputs.PreviousMonthNetPayByEmployee.GetValueOrDefault(employee.Id),
			leaveUnitsByDate: null,
			revision == null
				? new[] { IssueCodes.PayrollPolicyConfiguration, IssueCodes.CompensationRevisionRequired }
				: new[] { IssueCodes.PayrollPolicyConfiguration },
			PayrollRunRules.GetEffectiveEmploymentStartDate(employee),
			new PayrollStatutoryRuleSet(
				pfRule,
				revision == null ? [] : inputs.ProfessionalTaxSlabs.GetValueOrDefault(revision.StatutoryProfile) ?? [],
				EmployeeLifecycleEligibility.IsEmploymentCessationMonth(employee, year, month),
				inputs.EsiContexts.GetValueOrDefault(employee.Id), inputs.EsiConfigurationId)
			{ StatutoryProfile = inputs.ApplicationProfiles.GetValueOrDefault(employee.Id), PfHandledExternally = inputs.PfHandledExternally },
			revision);
	}
}
