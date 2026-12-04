using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.SalarySlips;
using ShikshaMitra.Security.UserScope;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;

namespace ShikshaMitra.HR.Reports;

public partial class PayrollSalaryDocumentRowReader(IRepository<PayslipDocument, Guid> documents,
	IRepository<SalarySlip, Guid> slips,
	HrReportEmployeeQueryService employees, PayrollScopedEmployeeResolver payrollScope, PayrollMonthCoverageReader coverage,
	IAsyncQueryableExecuter executer) : ITransientDependency
{
	public async Task<HrReportRowsResult> BuildAsync(HrReportRequestDto input, UserScopeContext scope, bool exportAllRows)
	{
		var statement = input.DataSource == HrReportDataSources.PayrollStatement;
		var from = statement ? input.Filters.FromDate : ParseMonth(input.Filters.Month);
		var to = statement ? input.Filters.ToDate : from;
		if (!from.HasValue || !to.HasValue || from > to || (statement && input.Filters.EmployeeIds?.Count != 1))
			throw new BusinessException("HR:Reports:PayrollDocumentPeriodRequired");
		var first = new DateOnly(from.Value.Year, from.Value.Month, 1);
		var last = new DateOnly(to.Value.Year, to.Value.Month, 1);
		if ((last.Year - first.Year) * 12 + last.Month - first.Month >= 120) throw new BusinessException("HR:Reports:PayrollDocumentRangeTooLong");
		var firstMonth = first.ToString("yyyy-MM");
		var lastMonth = last.ToString("yyyy-MM");
		var staff = HrReportEmployeeQueryService.ApplyEmployeeFilters(await employees.BuildScopedEmployeeQueryAsync(scope), input.Filters);
		var documentQuery = await documents.GetQueryableAsync();
		var currentDocuments = documentQuery.Where(x => x.TenantId == scope.TenantId &&
			!documentQuery.Any(later => later.SalarySlipId == x.SalarySlipId && later.Revision > x.Revision));
		var slipQuery = await slips.GetQueryableAsync();
		var official = from slip in slipQuery
					   join document in currentDocuments on slip.Id equals document.SalarySlipId
					   join employee in staff on slip.EmployeeId equals employee.Id
					   where slip.TenantId == scope.TenantId && (slip.Status == SalarySlipStatus.Finalized || slip.Status == SalarySlipStatus.Paid) &&
						   string.Compare(slip.MonthYear, firstMonth) >= 0 && string.Compare(slip.MonthYear, lastMonth) <= 0
					   select new DocumentRow
					   {
						   EmployeeId = slip.EmployeeId,
						   EmployeeCode = employee.EmployeeCode ?? "",
						   Month = slip.MonthYear,
						   FactsJson = document.FactsJson,
						   SnapshotJson = null,
						   TotalEarnings = slip.TotalEarning,
						   TotalDeduction = slip.TotalDeduction,
						   NetPay = slip.NetSalary,
						   EarningsJson = null,
						   DeductionsJson = null,
						   LeaveJson = null,
						   EmployeeName = null,
						   GrossSalary = null,
						   BasicSalary = null,
						   Salary = null,
						   PayableDays = null
					   };
		IQueryable<DocumentRow> query = official;
		// Salary documents and exports never expose unlocked payroll, including legacy IncludeDrafts requests.
		var financialTotals = await executer.FirstOrDefaultAsync(query.GroupBy(_ => 1).Select(group => new
		{
			Count = group.Count(),
			Earnings = group.Sum(row => row.TotalEarnings),
			Deductions = group.Sum(row => row.TotalDeduction),
			Net = group.Sum(row => row.NetPay)
		}));
		var total = financialTotals?.Count ?? 0;
		var warnings = new List<string>();
		if (!statement)
		{
			var monthCoverage = await coverage.ReadAsync(firstMonth, await payrollScope.GetEmployeeQueryForUserAsync(scope.UserId));
			var scopeLabel = HrUserScopeAccess.HasHrWideAccess(scope) ? "across the school" : "within your staff access";
			warnings.Add($"{monthCoverage.Issued} of {monthCoverage.EligibleOrIssued} staff finalized {scopeLabel}.");
			warnings.Add($"{total} issued staff included in this report.");
		}
		var take = exportAllRows ? HrReportRequestProcessor.MaxExportRows : input.PageSize;
		var skip = exportAllRows ? 0 : (input.Page - 1) * input.PageSize;
		var sort = input.Sorts?.FirstOrDefault();
		var sorted = sort?.Field switch
		{
			"netPay" => sort.Direction == "desc" ? query.OrderByDescending(x => x.NetPay).ThenBy(x => x.EmployeeCode) : query.OrderBy(x => x.NetPay).ThenBy(x => x.EmployeeCode),
			"totalDeduction" => sort.Direction == "desc" ? query.OrderByDescending(x => x.TotalDeduction).ThenBy(x => x.EmployeeCode) : query.OrderBy(x => x.TotalDeduction).ThenBy(x => x.EmployeeCode),
			"totalEarnings" => sort.Direction == "desc" ? query.OrderByDescending(x => x.TotalEarnings).ThenBy(x => x.EmployeeCode) : query.OrderBy(x => x.TotalEarnings).ThenBy(x => x.EmployeeCode),
			"month" => sort.Direction == "desc" ? query.OrderByDescending(x => x.Month).ThenBy(x => x.EmployeeCode) : query.OrderBy(x => x.Month).ThenBy(x => x.EmployeeCode),
			"employeeCode" when sort.Direction == "desc" => query.OrderByDescending(x => x.EmployeeCode).ThenBy(x => x.Month),
			_ => query.OrderBy(x => x.EmployeeCode).ThenBy(x => x.Month)
		};
		var records = total <= (statement ? 0 : skip) ? [] : await executer.ToListAsync(
			statement ? sorted.Take(HrReportRequestProcessor.MaxExportRows) : sorted.Skip(skip).Take(take));
		var rows = records.Select(ToRow).ToList();
		if (statement)
		{
			var employee = await executer.FirstOrDefaultAsync(staff.Select(x => new { x.Id, x.EmployeeCode, x.FirstName, x.LastName }));
			if (employee == null) return new([], 0, true);
			var months = rows.Select(x => x["month"]).ToHashSet();
			for (var index = 0; index <= (last.Year - first.Year) * 12 + last.Month - first.Month; index++)
			{
				var month = first.AddMonths(index);
				if (!months.Contains(month.ToString("yyyy-MM"))) rows.Add(new()
				{
					["__employeeId"] = employee.Id.ToString(),
					["month"] = month.ToString("yyyy-MM"),
					["employeeCode"] = employee.EmployeeCode,
					["employeeName"] = $"{employee.FirstName} {employee.LastName}".Trim(),
					["status"] = "Unavailable"
				});
			}
			rows = rows.OrderBy(x => x["month"]).ToList();
			total = rows.Count;
			if (!exportAllRows) rows = rows.Skip(skip).Take(take).ToList();
		}
		return new(rows, total, true)
		{
			Warnings = warnings,
			Totals = financialTotals == null ? new() : new()
			{ ["totalEarnings"] = financialTotals.Earnings, ["totalDeduction"] = financialTotals.Deductions, ["netPay"] = financialTotals.Net }
		};
	}
}
