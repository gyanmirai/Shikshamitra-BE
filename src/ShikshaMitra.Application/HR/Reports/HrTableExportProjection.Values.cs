using System;
using System.Linq;
using System.Text.Json;

namespace ShikshaMitra.HR.Reports;

public static partial class HrTableExportProjection
{
	public static object? Value(string table, string field, JsonElement row, DateOnly? schoolToday = null)
		=> new ExportRow(row).Value(table, field, schoolToday);

	private readonly partial struct ExportRow(JsonElement row)
	{
		private readonly JsonElement _row = row;

		public object? Value(string table, string field, DateOnly? schoolToday) => table switch
		{
			"employee-table" => Employee(field, schoolToday),
			"employee-icard-selection-table" => IdentityCard(field),
			"employee-onboarding-table" => Onboarding(field),
			"hr-icard-templates" when field == "status" => Activity(),
			"hr-shifts" when field == "isActive" => Activity(),
			"hr-document-settings" when field == "documentTypesString" => DocumentTypes(),
			"hr-performance-templates" => Performance(field),
			"hr-generated-report-history" => ReportHistory(field),
			"hr-leave-requests" or "hr-self-leave-history" => LeaveRequest(field),
			"hr-attendance-register" => Register(field),
			"hr-manual-attendance" => ManualAttendance(field),
			"hr-attendance-imports" when field == "isBatchLocked" => Get(field) is true ? "Locked" : "Unlocked",
			"hr-attendance-import-rows" => Import(field),
			"hr-policy-assignments" => Assignment(field),
			"hr-policy-versions" when field == "changeReason" => Get(field) ?? Get("summary"),
			"hr-policy-leave" when field is "buckets" or "entitlements" or "controls" => LeaveRules(field),
			"hr-pf-rules" => ProvidentFund(field),
			"hr-professional-tax" => ProfessionalTax(field),
			"hr-earning-components" or "hr-deduction-components" => SalaryComponent(field),
			"hr-payroll-registration-readiness" => Registration(field),
			"payroll-monthly-workbench-table" => Workbench(field),
			"payroll-review-sheet" => Review(field),
			"esi-employee-impact" => Insurance(field),
			_ when table.StartsWith("hr-policy-", StringComparison.Ordinal) => Policy(table, field),
			_ => Get(field)
		};

		// Resolve nested fields without creating a string array for every exported cell.
		private object? Get(ReadOnlySpan<char> path)
		{
			var value = _row;
			foreach (var range in path.Split('.'))
			{
				if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty(path[range], out value))
					return null;
			}

			return value.ValueKind switch
			{
				JsonValueKind.String => value.GetString(),
				JsonValueKind.Number => value.GetDecimal(),
				JsonValueKind.True => true,
				JsonValueKind.False => false,
				JsonValueKind.Null => null,
				_ => value.ToString()
			};
		}

		private string Text(string name) => Convert.ToString(Get(name)) ?? "";
		private string Activity() => Get("isActive") is true ? "Active" : "Inactive";

		private static string Join(params string[] values) =>
			string.Join(" ", values.Where(value => !string.IsNullOrWhiteSpace(value)));

		private string? Strings(string field, string separator) =>
			_row.TryGetProperty(field, out var values)
				? string.Join(separator, values.EnumerateArray().Select(x => x.GetString()))
				: null;
	}
}
