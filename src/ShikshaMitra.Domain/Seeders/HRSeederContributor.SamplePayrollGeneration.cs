using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Employees.Payroll;
using ShikshaMitra.HR.Payroll.Settings;
using ShikshaMitra.HR.Payroll.Compensation;
using ShikshaMitra.HR.Payroll.Statutory;
using ShikshaMitra.HR.Payroll.Templates;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace ShikshaMitra.Seeders;

public partial class HRSeederContributor
{
	private async Task SeedSamplePayrollForEmployeeIfNeededAsync(Guid employeeId, string? pfRuleId)
	{
		var hasPendingChanges = false;
		var employee = await _employeeRepository.FindAsync(employeeId);
		if (employee == null)
		{
			return;
		}

		var forceRepairSeededDemoPayroll = IsSeededDemoEmployee(employee);
		var existingComponents = await _employeePayrollComponentRepository.GetByEmployeeIdAsync(employeeId);
		var existingComponentsById = existingComponents
			.Where(x => x.ComponentId.HasValue)
			.GroupBy(x => (x.ComponentId!.Value, x.IsEarning))
			.ToDictionary(x => x.Key, x => x.First());
		var existingComponentsByName = existingComponents
			.Where(x => !string.IsNullOrWhiteSpace(x.Name) && !x.IsTemp)
			.GroupBy(x => (NormalizeSeedPayrollComponentName(x.Name), x.IsEarning))
			.ToDictionary(x => x.Key, x => x.First());
		var seededSalary = BuildSeededSalary(employee);
		var financialData = BuildSeedEmployeeFinancialData(employee);

		var payrollDetails = await _employeePayrollDetailsRepository.GetByEmployeeIdAsync(employeeId);
		if (payrollDetails == null)
		{
			var details = new EmployeePayrollDetails(GuidGenerator.Create(), employeeId);
			details.UpdateDetails(
				bankName: financialData.BankName,
				branchName: financialData.BranchName,
				accountHolderName: financialData.AccountHolderName,
				accountNumber: financialData.AccountNumber,
				ifscCode: financialData.IfscCode,
				pfRule: pfRuleId,
				epfNumber: financialData.EpfNumber,
				uanNumber: financialData.UanNumber,
				punchId: financialData.PunchId,
				totalWorkingHourPerMonth: financialData.TotalWorkingHourPerMonth);
			await _employeePayrollDetailsRepository.InsertAsync(details, autoSave: false);
			hasPendingChanges = true;
		}
		else if (forceRepairSeededDemoPayroll && ShouldRepairSeedPayrollDetails(
			         financialData,
			         pfRuleId,
			         payrollDetails.BankName,
			         payrollDetails.BranchName,
			         payrollDetails.AccountHolderName,
			         payrollDetails.AccountNumber,
			         payrollDetails.IfscCode,
			         payrollDetails.PfRule,
			         payrollDetails.EpfNumber,
			         payrollDetails.UanNumber,
			         payrollDetails.PunchId,
			         payrollDetails.TotalWorkingHourPerMonth))
		{
			payrollDetails.UpdateDetails(
				bankName: financialData.BankName,
				branchName: financialData.BranchName,
				accountHolderName: financialData.AccountHolderName,
				accountNumber: financialData.AccountNumber,
				ifscCode: financialData.IfscCode,
				pfRule: pfRuleId,
				epfNumber: financialData.EpfNumber,
				uanNumber: financialData.UanNumber,
				punchId: financialData.PunchId,
				totalWorkingHourPerMonth: financialData.TotalWorkingHourPerMonth);
			await _employeePayrollDetailsRepository.UpdateAsync(payrollDetails, autoSave: false);
			hasPendingChanges = true;
		}

		var earningMasters = (await _earningComponentRepository.GetListAsync())
			.Where(e => e.IsActive)
			.OrderBy(e => e.DisplayOrder)
			.ToList();
		var deductionMasters = (await _deductionComponentRepository.GetListAsync())
			.Where(d => d.IsActive)
			.OrderBy(d => d.DisplayOrder)
			.ToList();

		foreach (var master in earningMasters)
		{
			var amount = seededSalary.GetEarningAmount(master.Name);
			var isFixed = master.CalculationType == CalculationType.Amount;
			var isAdditional = IsAdditionalSeedEarning(master.Name);
			var existing = FindExistingSeedPayrollComponent(
				existingComponentsById,
				existingComponentsByName,
				master.Id,
				master.Name,
				isEarning: true);
			if (existing != null)
			{
				if (amount <= 0m)
				{
					await _employeePayrollComponentRepository.DeleteAsync(existing, autoSave: false);
					hasPendingChanges = true;
					continue;
				}

				if (forceRepairSeededDemoPayroll || existing.UsesMasterValue || existing.Amount == master.Amount)
				{
					existing.ComponentId = master.Id;
					existing.ApplicableMonth = isAdditional ? new DateTime(_clock.Now.Year, _clock.Now.Month, 1) : null;
					existing.UpdateComponent(
						master.Name,
						master.Description,
						amount,
						isFixed,
						isTemp: isAdditional,
						master.CalculationType == CalculationType.Amount
							? SalaryComponentType.Fixed
							: SalaryComponentType.Percentage,
						MapSalaryDependency(master.DependOn),
						usesMasterValue: false);
					await _employeePayrollComponentRepository.UpdateAsync(existing, autoSave: false);
					hasPendingChanges = true;
				}

				if (forceRepairSeededDemoPayroll)
				{
					hasPendingChanges |= await DeleteDuplicateSeedPayrollRowsAsync(
						existingComponents,
						existing.Id,
						master.Id,
						master.Name,
						isEarning: true);
				}

				continue;
			}

			if (amount <= 0m)
			{
				continue;
			}

			var row = new EmployeePayrollComponent(
				GuidGenerator.Create(),
				employeeId,
				master.Name,
				master.Id,
				master.Description,
				amount,
				isFixed,
				isTemp: isAdditional,
				applicableMonth: isAdditional ? new DateTime(_clock.Now.Year, _clock.Now.Month, 1) : null,
				master.CalculationType == CalculationType.Amount
					? SalaryComponentType.Fixed
					: SalaryComponentType.Percentage,
				MapSalaryDependency(master.DependOn),
				isEarning: true,
				usesMasterValue: false);
			await _employeePayrollComponentRepository.InsertAsync(row, autoSave: false);
			hasPendingChanges = true;
		}

		hasPendingChanges |= await SeedPayrollDeductionsAsync(employeeId, seededSalary, deductionMasters,
			forceRepairSeededDemoPayroll, existingComponents, existingComponentsById, existingComponentsByName);

		hasPendingChanges |= await EnsureSeededCompensationRevisionAsync(
			employee,
			seededSalary,
			earningMasters,
			deductionMasters,
			pfRuleId);

		if (hasPendingChanges)
		{
			await InvalidateUnlockedPayrollSnapshotsAsync(employeeId);
			await CurrentUnitOfWork.SaveChangesAsync();
		}
	}
}
