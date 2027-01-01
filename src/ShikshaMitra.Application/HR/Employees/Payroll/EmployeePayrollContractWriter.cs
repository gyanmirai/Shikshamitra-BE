using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.Payroll.SalaryStructure;
using ShikshaMitra.HR.Payroll.Settings;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Guids;

namespace ShikshaMitra.HR.Employees.Payroll;

public class EmployeePayrollContractWriter(
	IEmployeePayrollDetailsRepository payrollDetailsRepository,
	EmployeeBankAudit bankAudit,
	EmployeeSalaryStructurePersistenceWorkflow persistenceWorkflow,
	IGuidGenerator guidGenerator) : ITransientDependency
{
	public async Task SaveAsync(
		Guid employeeId,
		PayrollContract input,
		IEnumerable<EmployeePayrollResolvedLine<EarningComponent>> earningLines,
		IEnumerable<EmployeePayrollResolvedLine<DeductionComponent>> deductionLines)
	{
		var resolvedEarnings = earningLines.ToList();
		var resolvedDeductions = deductionLines.ToList();
		var amountPlan = EmployeePayrollComponentAmountPlanner.Create(resolvedEarnings, resolvedDeductions);
		var (payrollDetails, payrollDetailsExist, salaryGenerationRefreshed) = await PreparePayrollDetailsAsync(employeeId, input);
		var components = EmployeePayrollContractComponents.Build(
			employeeId, resolvedEarnings, resolvedDeductions, amountPlan, guidGenerator);
		await persistenceWorkflow.SaveAsync(
			employeeId, payrollDetails, payrollDetailsExist, components, salaryGenerationRefreshed);
	}

	private async Task<(EmployeePayrollDetails Details, bool Exists, bool SalaryGenerationRefreshed)> PreparePayrollDetailsAsync(
		Guid employeeId,
		PayrollContract input)
	{
		await bankAudit.LockAsync();
		var payrollDetails = await payrollDetailsRepository.GetByEmployeeIdAsync(employeeId);
		var before = new EmployeeBankAudit.Before(payrollDetails);
		if (payrollDetails == null)
		{
			payrollDetails = new EmployeePayrollDetails(guidGenerator.Create(), employeeId);
			payrollDetails.UpdateDetails(
				input.BankDetails?.BankName,
				input.BankDetails?.BranchName,
				input.BankDetails?.AccountHolderName,
				input.BankDetails?.AccountNumber,
				input.BankDetails?.IfscCode,
				input.SalaryDetails?.PfRuleId?.ToString(),
				null,
				null,
				input.SalaryDetails?.PunchId,
				input.SalaryDetails?.TotalWorkingHourPerMonth);
			ApplySalaryGeneration(payrollDetails, input.SalaryDetails);
			await bankAudit.RecordAsync(employeeId, before, payrollDetails);
			return (payrollDetails, false, input.SalaryDetails?.SourceSalaryTemplateVersionId.HasValue == true);
		}

		var bank = input.BankDetails;
		var salary = input.SalaryDetails;
		payrollDetails.UpdateDetails(
			bank != null ? bank.BankName : payrollDetails.BankName,
			bank != null ? bank.BranchName : payrollDetails.BranchName,
			bank != null ? bank.AccountHolderName : payrollDetails.AccountHolderName,
			bank != null ? bank.AccountNumber : payrollDetails.AccountNumber,
			bank != null ? bank.IfscCode : payrollDetails.IfscCode,
			salary != null ? salary.PfRuleId?.ToString() : payrollDetails.PfRule,
			payrollDetails.EpfNumber,
			payrollDetails.UanNumber,
			salary != null ? salary.PunchId : payrollDetails.PunchId,
			salary != null ? salary.TotalWorkingHourPerMonth : payrollDetails.TotalWorkingHourPerMonth);
		var salaryGenerationRefreshed = IsSalaryGenerationRefreshed(payrollDetails, salary);
		ApplySalaryGeneration(payrollDetails, salary);
		await bankAudit.RecordAsync(employeeId, before, payrollDetails);
		return (payrollDetails, true, salaryGenerationRefreshed);
	}

	private static bool IsSalaryGenerationRefreshed(
		EmployeePayrollDetails existing,
		SalaryDetailsContract? salary) =>
		salary?.SourceSalaryTemplateVersionId.HasValue == true &&
		salary.SalaryGeneratedAt.HasValue &&
		(existing.SourceSalaryTemplateVersionId != salary.SourceSalaryTemplateVersionId ||
		 existing.SalaryGeneratedAt != salary.SalaryGeneratedAt);

	private static void ApplySalaryGeneration(EmployeePayrollDetails payrollDetails, SalaryDetailsContract? salary)
	{
		if (salary == null)
		{
			return;
		}

		payrollDetails.SetSalaryGeneration(
			salary.QuotedSalaryBasis,
			salary.QuotedMonthlyAmount,
			salary.SourceSalaryTemplateId,
			salary.SourceSalaryTemplateVersionId,
			salary.SourceSalaryTemplateVersion,
			salary.SalaryGeneratedAt,
			salary.WasModifiedAfterGeneration);
	}
}
