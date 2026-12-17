using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.HR.Employees.Payroll;
using ShikshaMitra.HR.Payroll.Compensation;
using ShikshaMitra.HR.Payroll.Services;
using ShikshaMitra.HR.Payroll.Settings;
using ShikshaMitra.HR.Payroll.Templates;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

public sealed record PayrollCompensationRevisionResolution(
	EmployeeCompensationRevision Revision,
	List<EmployeePayrollComponent> Components);

public class PayrollCompensationRevisionResolver(
	IRepository<EmployeeCompensationRevision, Guid> revisionRepository,
	IRepository<EmployeeCompensationRevisionLine, Guid> lineRepository,
	IAsyncQueryableExecuter asyncExecuter)
	: ITransientDependency
{
	public async Task<IReadOnlyDictionary<Guid, PayrollCompensationRevisionResolution>> ResolveAsync(
		IReadOnlyCollection<Guid> employeeIds,
		int year,
		int month,
		ILookup<Guid, EmployeePayrollComponent> existingComponentsByEmployee)
	{
		using var revisionTracking = revisionRepository.DisableTracking();
		using var lineTracking = lineRepository.DisableTracking();
		var effective = await EffectiveRevisionsAsync(employeeIds, year, month);
		var effectiveByEmployee = (await asyncExecuter.ToListAsync(effective)).ToDictionary(x => x.EmployeeId);
		if (effectiveByEmployee.Count == 0)
		{
			return new Dictionary<Guid, PayrollCompensationRevisionResolution>();
		}

		var revisionIds = effectiveByEmployee.Values.Select(x => x.Id).ToHashSet();
		var lines = await lineRepository.GetListAsync(x => revisionIds.Contains(x.RevisionId));
		var linesByRevision = lines.ToLookup(x => x.RevisionId);
		var result = new Dictionary<Guid, PayrollCompensationRevisionResolution>();
		foreach (var (employeeId, revision) in effectiveByEmployee)
		{
			var components = linesByRevision[revision.Id]
				.OrderBy(x => x.DisplayOrder)
				.Select(x => new EmployeePayrollComponent(
					x.Id,
					employeeId,
					x.Name,
					x.ComponentId,
					x.Description,
					x.Amount,
					isFixed: true,
					isTemp: false,
					applicableMonth: null,
					x.ComponentType,
					x.DependOn,
					x.IsEarning,
					usesMasterValue: false,
					x.SemanticType))
				.ToList();
			ApplySnapshotFormulas(revision, components);
			components.AddRange(existingComponentsByEmployee[employeeId]
				.Where(x => x.IsTemp && PayrollComponentMonthScope.AppliesToMonth(x, year, month)));
			AddStatutorySourceComponents(revision, components);
			result[employeeId] = new PayrollCompensationRevisionResolution(revision, components);
		}

		return result;
	}

	// Year-end settlements need the agreed recurring gross only, without temporary earnings or template JSON.
	internal async Task<IReadOnlyDictionary<Guid, decimal>> ResolveGrossAsync(
		IReadOnlyCollection<Guid> employeeIds, int year, int month)
	{
		var effective = await EffectiveRevisionsAsync(employeeIds, year, month);
		var rows = await asyncExecuter.ToListAsync(effective.Select(x => new { x.EmployeeId, x.GrossSalary }));
		return rows.ToDictionary(x => x.EmployeeId, x => x.GrossSalary);
	}

	private async Task<IQueryable<EmployeeCompensationRevision>> EffectiveRevisionsAsync(
		IReadOnlyCollection<Guid> employeeIds, int year, int month)
	{
		var effectiveMonth = new DateTime(year, month, 1, 0, 0, 0, DateTimeKind.Utc);
		var ids = employeeIds.Distinct().ToArray();
		var revisions = await revisionRepository.GetQueryableAsync();
		var approved = revisions.Where(x =>
			x.Status == CompensationRevisionStatus.Approved && x.EffectiveMonth <= effectiveMonth);

		// The employee equality lets PostgreSQL seek the latest revision in the tenant/employee index.
		// Comparing two copies of the whole roster can produce a quadratic anti join on fresh data.
		return approved.Where(x => Enumerable.Contains(ids, x.EmployeeId) &&
			x.Id == approved.Where(other => other.EmployeeId == x.EmployeeId)
				.OrderByDescending(other => other.EffectiveMonth)
				.ThenByDescending(other => other.RevisionNumber)
				.Select(other => other.Id)
				.First());
	}

	internal static void ApplySnapshotFormulas(EmployeeCompensationRevision revision, List<EmployeePayrollComponent> components)
	{
		if (components.Where(x => x.IsEarning).Sum(x => x.Amount) != revision.GrossSalary)
			throw new BusinessException(HRErrorCodes.SalaryTemplateAllocationMismatch).WithData("revisionId", revision.Id);
		SalaryTemplateCalculationDto snapshot;
		try
		{
			snapshot = JsonSerializer.Deserialize<SalaryTemplateCalculationDto>(revision.CalculationSnapshotJson)
				?? throw new JsonException("Compensation snapshot is empty.");
		}
		catch (JsonException ex)
		{
			throw new BusinessException("HR:Payroll:CompensationRevisionSnapshotInvalid", innerException: ex);
		}
		var lines = snapshot.Earnings.Concat(snapshot.Deductions).ToDictionary(x => x.ComponentId);
		foreach (var component in components)
		{
			if (!component.ComponentId.HasValue || !lines.TryGetValue(component.ComponentId.Value, out var line) || line.IsStatutory) continue;
			if (!Enum.TryParse<SalaryTemplateFormulaType>(line.FormulaType.Replace("_", string.Empty), true, out var type))
				throw new BusinessException("HR:Payroll:CompensationRevisionSnapshotInvalid");
			component.Formula = new PayrollComponentFormula(type, line.FormulaValue, line.BasisComponentId);
		}
	}

	private static void AddStatutorySourceComponents(
		EmployeeCompensationRevision revision,
		ICollection<EmployeePayrollComponent> components)
	{
		SalaryTemplateCalculationDto calculation;
		try
		{
			calculation = JsonSerializer.Deserialize<SalaryTemplateCalculationDto>(revision.CalculationSnapshotJson)
				?? throw new JsonException("Compensation calculation snapshot is empty.");
		}
		catch (JsonException exception)
		{
			throw new BusinessException("HR:Payroll:CompensationRevisionSnapshotInvalid", innerException: exception)
				.WithData("revisionId", revision.Id);
		}

		foreach (var line in calculation.Deductions.Where(x => x.IsStatutory &&
			x.SemanticType is "EMPLOYEE_PROVIDENT_FUND" or "PROFESSIONAL_TAX"))
		{
			if (!PayrollComponentSemanticTypeCodes.TryParse(line.SemanticType, out var semanticType) ||
				components.Any(x => !x.IsEarning && x.SemanticType == semanticType))
			{
				continue;
			}

			components.Add(new EmployeePayrollComponent(
				line.ComponentId,
				revision.EmployeeId,
				line.Name,
				line.ComponentId == Guid.Empty ? null : line.ComponentId,
				"System-calculated statutory deduction",
				0m,
				isFixed: true,
				isTemp: false,
				applicableMonth: null,
				SalaryComponentType.Fixed,
				SalaryComponentDependency.None,
				isEarning: false,
				usesMasterValue: false,
				semanticType,
				line.SemanticType == "EMPLOYEE_PROVIDENT_FUND" ? calculation.PfRuleId : null));
		}
	}
}
