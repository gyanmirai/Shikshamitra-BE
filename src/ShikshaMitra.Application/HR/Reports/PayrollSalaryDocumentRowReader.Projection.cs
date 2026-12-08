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

public partial class PayrollSalaryDocumentRowReader
{
	private static DateOnly? ParseMonth(string? month) => DateOnly.TryParseExact(month + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed) ? parsed : null;
	internal static Dictionary<string, string?> ToRow(DocumentRow row)
	{
		var facts = row.FactsJson == null ? null : JsonSerializer.Deserialize<SalarySlipDto>(row.FactsJson);
		var deductions = facts?.Deductions.Select(x => (x.Name, x.Amount)).ToList() ?? ReadLines(row.DeductionsJson);
		decimal Sum(params string[] names) => deductions.Where(x => names.Any(name => string.Equals(x.Name.Replace(" ", ""), name, StringComparison.OrdinalIgnoreCase))).Sum(x => x.Amount);
		bool Named(string name, params string[] aliases) => aliases.Any(alias => string.Equals(name.Replace(" ", ""), alias, StringComparison.OrdinalIgnoreCase));
		decimal? LegacyAmount(Guid? ruleId, Func<(string Name, decimal Amount), bool> matches)
		{
			var identified = deductions.Where(matches).ToList();
			return identified.Count > 0 ? identified.Sum(x => x.Amount) : ruleId.HasValue ? null : 0m;
		}
		var application = facts?.StatutoryApplication ?? (row.SnapshotJson == null ? null : JsonSerializer.Deserialize<ShikshaMitra.HR.Payroll.Statutory.PayrollStatutoryApplication>(row.SnapshotJson));
		var pf = application?.ProvidentFund.AppliedEmployeeAmount ?? LegacyAmount(facts?.ProvidentFundRuleId,
			x => x.Name.Contains("Provident", StringComparison.OrdinalIgnoreCase) || Named(x.Name, "PF", "EPF"));
		var esi = application?.EmployeeStateInsurance.AppliedEmployeeAmount ?? LegacyAmount(facts?.EmployeeStateInsuranceRuleId,
			x => x.Name.Contains("Insurance", StringComparison.OrdinalIgnoreCase) || Named(x.Name, "ESIC", "ESI"));
		var typedDeductions = facts?.StatutoryDeductionAmounts ?? (row.SnapshotJson == null || row.DeductionsJson == null ? null : ShikshaMitra.HR.Payroll.SalarySlips.SalarySlipProjection.ReadStatutoryDeductions(row.DeductionsJson));
		var pt = typedDeductions?.GetValueOrDefault("pt") ?? LegacyAmount(facts?.ProfessionalTaxRuleId,
			x => x.Name.Contains("Professional", StringComparison.OrdinalIgnoreCase) || Named(x.Name, "PT", "P.T."));
		var tds = typedDeductions?.GetValueOrDefault("tds") ?? Sum("TDS", "T.D.S.", "TaxDeductedAtSource");
		var leave = facts?.LeaveUnitsByType ?? (row.LeaveJson == null ? null : JsonSerializer.Deserialize<Dictionary<string, decimal>>(row.LeaveJson));
		string? Money(decimal? value) => value?.ToString("0.00", CultureInfo.InvariantCulture);
		return new()
		{
			["__components"] = HrReportingSavedComponents.Serialize(facts, row.EarningsJson, row.DeductionsJson),
			["__employeeId"] = row.EmployeeId.ToString(),
			["payrollDepartment"] = facts?.Department,
			["month"] = row.Month,
			["employeeCode"] = facts?.EmployeeCode ?? row.EmployeeCode,
			["employeeName"] = facts?.EmployeeName ?? row.EmployeeName,
			["designation"] = facts?.Designation,
			["dateOfJoining"] = facts?.DateOfJoining?.ToString("yyyy-MM-dd"),
			["bankAccount"] = facts?.MaskedAccountNumber,
			["salary"] = Money(facts?.FullGrossSalary ?? row.Salary),
			["grossSalary"] = Money(facts?.GrossSalary ?? row.GrossSalary),
			["basicSalary"] = Money(facts?.BasicSalary ?? row.BasicSalary),
			["totalEarnings"] = Money(row.TotalEarnings),
			["pfSalary"] = Money(application?.ProvidentFund is { Apply: true, Eligible: true } ? application.ProvidentFund.ContributionWages : application == null ? null : 0m),
			["pfNumber"] = facts?.EpfNumber ?? application?.Profile.PfNumber,
			["esicNumber"] = facts?.EmployeeStateInsuranceNumber ?? application?.Profile.EsicInsuranceNumber,
			["pf"] = Money(pf),
			["pt"] = Money(pt),
			["tds"] = Money(tds),
			["esic"] = Money(esi),
			["otherDeductions"] = Money(row.TotalDeduction - pf - pt - tds - esi),
			["totalDeduction"] = Money(row.TotalDeduction),
			["netPay"] = Money(row.NetPay),
			["casualLeaveDays"] = Money(leave?.GetValueOrDefault("CL")),
			["paidLeaveDays"] = Money(leave == null ? null : leave.GetValueOrDefault("CL") + leave.GetValueOrDefault("PAID")),
			["unpaidLeaveDays"] = Money(leave?.GetValueOrDefault("UNPAID")),
			["payableDays"] = Money(facts?.PayableDays ?? row.PayableDays),
			["status"] = facts == null ? "Preview" : "Issued"
		};
	}
	private static List<(string Name, decimal Amount)> ReadLines(string? json)
	{
		if (json == null) return [];
		using var document = JsonDocument.Parse(json);
		return document.RootElement.EnumerateArray().Select(line =>
		{
			var properties = line.EnumerateObject().ToDictionary(x => x.Name, x => x.Value, StringComparer.OrdinalIgnoreCase);
			return (properties["name"].GetString() ?? "", properties["amount"].GetDecimal());
		}).ToList();
	}
	internal class DocumentRow
	{
		public Guid EmployeeId { get; set; }
		public string EmployeeCode { get; set; } = "";
		public string Month { get; set; } = "";
		public string? EmployeeName { get; set; }
		public string? FactsJson { get; set; }
		public string? SnapshotJson { get; set; }
		public string? EarningsJson { get; set; }
		public string? DeductionsJson { get; set; }
		public string? LeaveJson { get; set; }
		public decimal? Salary { get; set; }
		public decimal? BasicSalary { get; set; }
		public decimal? GrossSalary { get; set; }
		public decimal? PayableDays { get; set; }
		public decimal TotalEarnings { get; set; }
		public decimal TotalDeduction { get; set; }
		public decimal NetPay { get; set; }
	}
}
