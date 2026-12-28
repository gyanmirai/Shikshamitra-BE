using System;
using System.Globalization;
using System.Linq;
using System.Text.Json;

namespace ShikshaMitra.HR.Reports;

public static partial class HrTableExportProjection
{
	private readonly partial struct ExportRow
	{
		private object? ProvidentFund(string field) => field switch
		{
			"contributionBasis" => Text(field) == "BasicAndDearnessAllowance" ? "Basic + DA" : "Basic",
			"wageCeiling" => Get(field) ?? "No ceiling",
			"isActive" => Activity(),
			_ => Get(field)
		};

		private object? ProfessionalTax(string field) => field switch
		{
			"toSalary" => Get(field) ?? "No upper limit",
			"deductInCessationMonth" => Get(field) is true ? "Deduct" : "Do not deduct",
			_ => Get(field)
		};

		private object? SalaryComponent(string field) => field switch
		{
			"earningComponentName" or "deductionComponentName" => Get("name"),
			"earningType" or "deductionType" => Text("componentType").ToUpperInvariant(),
			"calculationType" => Text(field).ToUpperInvariant(),
			"amount" => Text("calculationType") == "Percentage" ? Get("percentage") : Get("amount"),
			"customComponent.componentName" => Text("dependOn") == "Gross"
				? "Gross Salary"
				: Get("selectedEarningComponentName") ?? Get("selectedDeductionComponentName"),
			"visibleInPayslip" => Get(field) is true ? "Yes" : "No",
			_ => Get(field)
		};

		private object? Registration(string field) => field switch
		{
			"applyPf" when Get("pfHandledExternally") is true => "Handled outside ShikshaMitra",
			"applyPf" => RegistrationStatus(field, "pfNumberPresent"),
			"pensionMember" when Get("pfHandledExternally") is true || Get("applyPf") is not true => "Not applicable",
			"pensionMember" => Get(field) switch { true => "Yes", false => "No", _ => "Needs answer" },
			"applyEsic" => RegistrationStatus(field, "esicNumberPresent"),
			_ => Get(field)
		};

		private string RegistrationStatus(string field, string numberPresent)
		{
			if (Get(field) is not true) return "Turned off";
			return Get(numberPresent) is true ? "Number recorded" : "Number missing";
		}

		private object? Workbench(string field) => field switch
		{
			"employeeName" => Join(Text("employeeName"), Text("employeeIdentifier"), Text("employeeGroup")),
			"netSalary" => Get("netPay"),
			"status" when Get("isLocked") is true => "LOCKED",
			"status" when Get("isSubmitted") is true => "SUBMITTED",
			"status" => Get("reviewStatus"),
			"payableDays" or "fullGrossSalary" or "grossSalary" or "additionalEarnings"
				when Get("isIssuedWithoutRegisterDetails") is true => null,
			"issueFilter" => PayrollIssues(_row),
			_ => Get(field)
		};

		private object? Review(string field) => field switch
		{
			"netSalary" => Get("netPay"),
			"earningBreakdown" => Breakdown("earningComponents"),
			"deductionBreakdown" => Breakdown("deductionComponents"),
			_ => Get(field)
		};

		private string? Breakdown(string field)
		{
			if (!_row.TryGetProperty(field, out var components) || components.ValueKind != JsonValueKind.Array)
				return null;

			return string.Join("\n", components.EnumerateArray().Select(component =>
				$"{component.GetProperty("name").GetString()} {component.GetProperty("amount").GetDecimal().ToString("N2", CultureInfo.InvariantCulture)}"));
		}

		private object? Insurance(string field)
		{
			if (field == "employeeName")
			{
				var code = Text("employeeIdentifier");
				return Join(Text("employeeName"), code.Length == 0 ? "No staff code" : code);
			}

			if (field != "readiness") return Get(field);
			if (_row.TryGetProperty("issues", out var issues) && issues.GetArrayLength() > 0)
				return string.Join("; ", issues.EnumerateArray().Select(x => x.GetProperty("title").GetString()));

			return Get("isCovered") is true ? "Ready" : "No action needed";
		}
	}
}
