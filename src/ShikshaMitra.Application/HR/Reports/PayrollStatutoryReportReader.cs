using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.Common;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.Compensation;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.SalarySlips;
using ShikshaMitra.Security.UserScope;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;

namespace ShikshaMitra.HR.Reports;

/// <summary>Reads one month of issued payslips for the PF, ESI and professional tax reports.</summary>
public class PayrollStatutoryReportReader(IRepository<PayslipDocument, Guid> documents, IRepository<SalarySlip, Guid> slips,
	IRepository<EmployeeCompensationRevision, Guid> revisions, PayrollScopedEmployeeResolver payrollScope,
	PayrollMonthCoverageReader coverage, IAsyncQueryableExecuter executer) : ITransientDependency
{
	private const int BatchSize = 200;

	public async IAsyncEnumerable<Dictionary<string, object?>> ReadAsync(string source, string month, IQueryable<Employee> staff,
		UserScopeContext scope, List<string> warnings, Func<Task>? ensureActive = null)
	{
		var documentQuery = await documents.GetQueryableAsync();
		var issued = from slip in await slips.GetQueryableAsync()
					 join document in documentQuery.Where(x => x.TenantId == scope.TenantId &&
						 !documentQuery.Any(later => later.SalarySlipId == x.SalarySlipId && later.Revision > x.Revision))
						 on slip.Id equals document.SalarySlipId
					 join employee in staff on slip.EmployeeId equals employee.Id
					 where slip.TenantId == scope.TenantId && slip.MonthYear == month &&
						 (slip.Status == SalarySlipStatus.Finalized || slip.Status == SalarySlipStatus.Paid)
					 orderby employee.EmployeeCode, slip.Id
					 select new
					 {
						 slip.EmployeeId, slip.CompensationRevisionId, document.FactsJson, employee.Department, employee.DateOfBirth,
						 LeavingDate = employee.EmployeeStatusType == EmployeeStatusType.Left || employee.EmployeeStatusType == EmployeeStatusType.Retired
							 ? employee.StatusEffectiveDate : null
					 };

		var count = 0;
		var checks = 0;
		var unknownPension = 0;
		var issuedCount = 0;
		while (true)
		{
			if (ensureActive != null && issuedCount % (BatchSize * 10) == 0) await ensureActive();
			var batch = await executer.ToListAsync(issued.Skip(issuedCount).Take(BatchSize));
			issuedCount += batch.Count;
			var states = source == HrReportDataSources.PayrollProfessionalTax
				? await ReadStatesAsync(batch.Select(x => x.CompensationRevisionId).OfType<Guid>().Distinct().ToArray()) : [];
			foreach (var payslip in batch)
			{
				var facts = JsonSerializer.Deserialize<SalarySlipDto>(payslip.FactsJson)!;
				var state = payslip.CompensationRevisionId is { } revision ? states.GetValueOrDefault(revision) : null;
				var row = PayrollStatutoryReportRows.Build(source, facts, new(payslip.DateOfBirth, payslip.LeavingDate, state));
				if (row == null) continue;
				row["__employeeId"] = payslip.EmployeeId;
				row["department"] = payslip.Department;
				count++;
				if (row["needsCheck"] is true) checks++;
				if (source == HrReportDataSources.PayrollProvidentFund && row["schoolPfShare"] == null) unknownPension++;
				yield return row;
			}
			if (batch.Count < BatchSize) break;
		}
		warnings.AddRange(await WarningsAsync(source, month, scope, count, issuedCount, checks, unknownPension));
	}

	// The compensation revision keeps the state that payroll used, even after a tax rule is edited.
	private async Task<Dictionary<Guid, string>> ReadStatesAsync(Guid[] ids) =>
		(await executer.ToListAsync((await revisions.GetQueryableAsync()).Where(x => Enumerable.Contains(ids, x.Id))
			.Select(x => new { x.Id, x.StatutoryProfile }))).ToDictionary(x => x.Id, x => x.StatutoryProfile);

	private async Task<List<string>> WarningsAsync(string source, string month, UserScopeContext scope,
		int count, int issuedCount, int checks, int unknownPension)
	{
		var monthCoverage = await coverage.ReadAsync(month, await payrollScope.GetEmployeeQueryForUserAsync(scope.UserId));
		var scheme = source switch
		{
			HrReportDataSources.PayrollProvidentFund => "PF",
			HrReportDataSources.PayrollStateInsurance => "ESI",
			_ => "professional tax"
		};
		var warnings = new List<string>
		{
			$"{monthCoverage.Issued} of {monthCoverage.EligibleOrIssued} staff finalized {(HrUserScopeAccess.HasHrWideAccess(scope) ? "across the school" : "within your staff access")}.",
			$"{count} of {issuedCount} issued payslips in this selection include {scheme}."
		};
		if (checks > 0) warnings.Add($"Staff to check before filing: {checks}.");
		if (unknownPension > 0) warnings.Add($"Pension totals are incomplete. Staff left out because their pension share is unknown: {unknownPension}.");
		return warnings;
	}
}
