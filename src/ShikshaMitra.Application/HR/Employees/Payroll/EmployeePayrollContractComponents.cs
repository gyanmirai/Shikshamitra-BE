using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.Payroll.SalaryStructure;
using ShikshaMitra.HR.Payroll.Settings;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Guids;

namespace ShikshaMitra.HR.Employees.Payroll;

internal static class EmployeePayrollContractComponents
{
	internal static List<EmployeePayrollComponent> Build(
		Guid employeeId,
		IEnumerable<EmployeePayrollResolvedLine<EarningComponent>> earningLines,
		IEnumerable<EmployeePayrollResolvedLine<DeductionComponent>> deductionLines,
		EmployeePayrollComponentAmountPlan amountPlan,
		IGuidGenerator guidGenerator)
	{
		var components = new List<EmployeePayrollComponent>();
		foreach (var resolved in earningLines)
		{
			components.Add(BuildEarningComponent(employeeId, resolved, amountPlan, guidGenerator));
		}

		foreach (var resolved in deductionLines)
		{
			components.Add(BuildDeductionComponent(employeeId, resolved, amountPlan, guidGenerator));
		}

		return components;
	}

	private static EmployeePayrollComponent BuildEarningComponent(
		Guid employeeId,
		EmployeePayrollResolvedLine<EarningComponent> resolved,
		EmployeePayrollComponentAmountPlan amountPlan,
		IGuidGenerator guidGenerator)
	{
		var line = resolved.Line;
		var master = resolved.Master;
		var amount = EmployeePayrollComponentAmountPlanner.ResolveEarningLineAmount(
			resolved,
			amountPlan.EarningAmountsByComponentId)!.Value;
		var isFixed = line.UsesMasterValue == false
			? true
			: master is not null
			? master.CalculationType == CalculationType.Amount
			: line.IsFixed ?? resolved.ExistingPayrollComponent?.IsFixed ?? false;

		return new EmployeePayrollComponent(
			guidGenerator.Create(),
			employeeId,
			master?.Name ?? line.Name.Trim(),
			master?.Id,
			master?.Description ?? resolved.ExistingPayrollComponent?.Description,
			amount,
			isFixed,
			isTemp: line.IsTemp ?? resolved.ExistingPayrollComponent?.IsTemp ?? master is null,
			applicableMonth: line.ApplicableMonth ?? resolved.ExistingPayrollComponent?.ApplicableMonth,
			line.UsesMasterValue == false
				? SalaryComponentType.Fixed
				: master is null
				? resolved.ExistingPayrollComponent?.ComponentType ?? SalaryComponentType.Fixed
				: master.CalculationType == CalculationType.Amount
				? SalaryComponentType.Fixed
				: SalaryComponentType.Percentage,
			line.UsesMasterValue == false
				? SalaryComponentDependency.None
				: master is null ? resolved.ExistingPayrollComponent?.DependOn : PayrollComponentImpactProjection.MapDependency(master.DependOn),
			isEarning: true,
			usesMasterValue: EmployeePayrollComponentAmountPlanner.ShouldUseMasterValue(resolved, amount),
			semanticType: line.SemanticType,
			statutoryRuleId: line.StatutoryRuleId);
	}

	private static EmployeePayrollComponent BuildDeductionComponent(
		Guid employeeId,
		EmployeePayrollResolvedLine<DeductionComponent> resolved,
		EmployeePayrollComponentAmountPlan amountPlan,
		IGuidGenerator guidGenerator)
	{
		var line = resolved.Line;
		var master = resolved.Master;
		var amount = EmployeePayrollComponentAmountPlanner.ResolveDeductionLineAmount(
			resolved,
			amountPlan.DeductionAmountsByComponentId)!.Value;
		var isFixed = line.UsesMasterValue == false
			? true
			: master is not null
			? master.CalculationType == CalculationType.Amount
			: line.IsFixed ?? resolved.ExistingPayrollComponent?.IsFixed ?? false;

		return new EmployeePayrollComponent(
			guidGenerator.Create(),
			employeeId,
			master?.Name ?? line.Name.Trim(),
			master?.Id,
			master?.Description ?? resolved.ExistingPayrollComponent?.Description,
			amount,
			isFixed,
			isTemp: line.IsTemp ?? resolved.ExistingPayrollComponent?.IsTemp ?? master is null,
			applicableMonth: line.ApplicableMonth ?? resolved.ExistingPayrollComponent?.ApplicableMonth,
			line.UsesMasterValue == false
				? SalaryComponentType.Fixed
				: master is null
				? resolved.ExistingPayrollComponent?.ComponentType ?? SalaryComponentType.Fixed
				: master.CalculationType == CalculationType.Amount
				? SalaryComponentType.Fixed
				: SalaryComponentType.Percentage,
			line.UsesMasterValue == false
				? SalaryComponentDependency.None
				: master is null ? resolved.ExistingPayrollComponent?.DependOn : PayrollComponentImpactProjection.MapDependency(master.DependOn),
			isEarning: false,
			usesMasterValue: EmployeePayrollComponentAmountPlanner.ShouldUseMasterValue(resolved, amount),
			semanticType: line.SemanticType,
			statutoryRuleId: line.StatutoryRuleId);
	}
}
