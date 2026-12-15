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
	private async Task<bool> EnsureSeededCompensationRevisionAsync(
		Employee employee,
		SeededSalaryProfile seededSalary,
		IReadOnlyList<EarningComponent> earningMasters,
		IReadOnlyList<DeductionComponent> deductionMasters,
		string? pfRuleId)
	{
		if ((await _compensationRevisionRepository.GetListAsync(x => x.EmployeeId == employee.Id)).Count > 0)
		{
			return false;
		}

		var template = (await _salaryStructureTemplateRepository.GetListAsync())
			.FirstOrDefault(x => x.IsDefault && x.PublishedVersion.HasValue);
		var templateVersion = template == null
			? null
			: (await _salaryStructureTemplateVersionRepository.GetListAsync(x => x.TemplateId == template.Id))
				.FirstOrDefault(x => x.VersionNumber == template.PublishedVersion);
		var employerProvidentFund = seededSalary.GetDeductionAmount("Provident Fund (PF)");
		var employerCost = seededSalary.GrossSalary + employerProvidentFund;
		var deductions = seededSalary.Deductions.Values.Sum();
		var revision = new EmployeeCompensationRevision(
			GuidGenerator.Create(),
			CurrentTenant.Id,
			employee.Id,
			1,
			new DateTime(2022, 4, 1, 0, 0, 0, DateTimeKind.Utc));
		var snapshot = JsonSerializer.Serialize(new
		{
			Gross = seededSalary.GrossSalary,
			Earnings = earningMasters.Where(x => !IsAdditionalSeedEarning(x.Name) && seededSalary.GetEarningAmount(x.Name) > 0m).Select(x => new
			{
				ComponentId = x.Id,
				x.Name,
				Amount = seededSalary.GetEarningAmount(x.Name),
				FormulaType = "FIXED_AMOUNT",
				FormulaValue = seededSalary.GetEarningAmount(x.Name),
				SemanticType = PayrollComponentSemanticTypeCodes.ToCode(ResolveSeededSemanticType(x.Name))
			}),
			Deductions = new object[]
			{
				new
				{
					ComponentId = deductionMasters.First(x => x.Name == "Provident Fund (PF)").Id,
					Name = "Provident Fund (PF)",
					IsStatutory = true,
					SemanticType = "EMPLOYEE_PROVIDENT_FUND"
				},
				new
				{
					ComponentId = deductionMasters.First(x => x.Name == "Professional Tax").Id,
					Name = "Professional Tax",
					IsStatutory = true,
					SemanticType = "PROFESSIONAL_TAX"
				}
			},
			PfRuleId = Guid.TryParse(pfRuleId, out var parsedPfRuleId) ? parsedPfRuleId : (Guid?)null
		});
		revision.ReplaceDraft(
			revision.EffectiveMonth,
			SalaryInputBasis.EmployerCost,
			CompensationProtectionPolicy.ProtectEmployerCost,
			employerCost,
			employerCost,
			seededSalary.GrossSalary,
			seededSalary.GrossSalary - deductions,
			employerCost,
			template?.Id,
			templateVersion?.Id,
			templateVersion?.VersionNumber,
			Guid.TryParse(pfRuleId, out parsedPfRuleId) ? parsedPfRuleId : null,
			"IN-GJ",
			snapshot);
		var esiPolicy = await _esiPolicyRepository.GetAsync(x => x.IsDefault);
		revision.SetEsiAssignment(EsiManagement.InPlatform, esiPolicy.Id, null);
		var submitterId = GuidGenerator.Create();
		revision.Submit(submitterId, new DateTime(2022, 4, 1, 0, 0, 0, DateTimeKind.Utc));
		revision.Approve(GuidGenerator.Create(), new DateTime(2022, 4, 1, 0, 1, 0, DateTimeKind.Utc));
		await _compensationRevisionRepository.InsertAsync(revision, autoSave: false);

		var lines = new List<EmployeeCompensationRevisionLine>();
		foreach (var master in earningMasters.Where(x => !IsAdditionalSeedEarning(x.Name)))
		{
			var amount = seededSalary.GetEarningAmount(master.Name);
			if (amount <= 0m)
			{
				continue;
			}

			lines.Add(new EmployeeCompensationRevisionLine(
				GuidGenerator.Create(), CurrentTenant.Id, revision.Id, employee.Id, master.Id,
				master.Name, master.Description, amount, isEarning: true,
				ResolveSeededSemanticType(master.Name), CompensationLineSource.Template, lines.Count));
		}

		foreach (var master in deductionMasters.Where(x => x.Name is not "Provident Fund (PF)" and not "Professional Tax"))
		{
			var amount = seededSalary.GetDeductionAmount(master.Name);
			if (amount <= 0m)
			{
				continue;
			}

			lines.Add(new EmployeeCompensationRevisionLine(
				GuidGenerator.Create(), CurrentTenant.Id, revision.Id, employee.Id, master.Id,
				master.Name, master.Description, amount, isEarning: false,
				PayrollComponentSemanticType.Ordinary, CompensationLineSource.Template, lines.Count));
		}

		await _compensationRevisionLineRepository.InsertManyAsync(lines, autoSave: false);
		return true;
	}

	private static bool IsAdditionalSeedEarning(string name) => name is "Performance Bonus" or "Incentive";

	private static PayrollComponentSemanticType ResolveSeededSemanticType(string componentName) =>
		componentName switch
		{
			"Basic Salary" => PayrollComponentSemanticType.Basic,
			"Dearness Allowance (DA)" => PayrollComponentSemanticType.DearnessAllowance,
			"Special Allowance" => PayrollComponentSemanticType.BalancingEarning,
			_ => PayrollComponentSemanticType.Ordinary
		};

	internal static EmployeePayrollComponent? FindExistingSeedPayrollComponent(
		IReadOnlyDictionary<(Guid ComponentId, bool IsEarning), EmployeePayrollComponent> existingComponentsById,
		IReadOnlyDictionary<(string Name, bool IsEarning), EmployeePayrollComponent> existingComponentsByName,
		Guid componentId,
		string componentName,
		bool isEarning)
	{
		if (existingComponentsById.TryGetValue((componentId, isEarning), out var byId))
		{
			return byId;
		}

		return existingComponentsByName.TryGetValue(
			(NormalizeSeedPayrollComponentName(componentName), isEarning),
			out var byName)
			? byName
			: null;
	}

	private async Task<bool> DeleteDuplicateSeedPayrollRowsAsync(
		IEnumerable<EmployeePayrollComponent> existingComponents,
		Guid keepId,
		Guid componentId,
		string componentName,
		bool isEarning)
	{
		var normalizedName = NormalizeSeedPayrollComponentName(componentName);
		var duplicates = existingComponents
			.Where(x =>
				x.Id != keepId &&
				x.IsEarning == isEarning &&
				!x.IsTemp &&
				((x.ComponentId.HasValue && x.ComponentId.Value == componentId) ||
				 NormalizeSeedPayrollComponentName(x.Name) == normalizedName))
			.ToList();

		foreach (var duplicate in duplicates)
		{
			await _employeePayrollComponentRepository.DeleteAsync(duplicate, autoSave: false);
		}

		return duplicates.Count > 0;
	}

	private static string NormalizeSeedPayrollComponentName(string? name) =>
		(name ?? string.Empty).Trim().ToUpperInvariant();
}
