using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;

namespace ShikshaMitra.HR.Reports;

public static partial class HrTableExportProjection
{
	public static object? QueryValue(string table, HrReportFieldDto field, JsonElement exported, JsonElement raw, DateOnly today)
	{
		var display = Value(table, field.Id, exported, today);
		if (field.Id == "fullName" && table is ("employee-table" or "employee-icard-selection-table"))
			return new HrOperationalTextValue(display, exported.TryGetProperty("fullName", out var name) ? name.GetString() : null);
		var primary = (table, field.Id) switch {
			("employee-onboarding-table", "candidate") => "fullName",
			("employee-onboarding-table", "position") => "positionAppliedFor",
			("hr-manual-attendance", "fullName") => "fullName",
			("hr-leave-requests" or "hr-self-leave-history", "name") => "name",
			("hr-attendance-register" or "hr-attendance-import-rows" or "payroll-monthly-workbench-table" or "esi-employee-impact", "employeeName") => "employeeName",
			("hr-policy-calendar" or "hr-policy-assignments", "effective") => "effectiveFrom",
			_ => null
		};
		if (primary != null) return new HrOperationalTextValue(display, exported.TryGetProperty(primary, out var order) ? order.ToString() : null);
		if (field.Type != "enum" || display == null) return display;
		// Derived status labels may intentionally distinguish values with the same native code.
		if ((table == "employee-table" && field.Id == "statusValue") || (table == "hr-manual-attendance" && field.Id is ("status" or "attendanceStatus")) || (table == "hr-attendance-import-rows" && field.Id == "attendanceStatus")) return display;
		var key = (table, field.Id) switch {
			("employee-table", "genderValue") => "gender",
			("hr-earning-components", "earningType") or ("hr-deduction-components", "deductionType") => "componentType",
			("hr-policy-assignments", "sourceType") => "targetType",
			("hr-policy-assignments", "status") => "isActive",
			("hr-attendance-import-rows", "attendanceStatus") => "statusCode",
			_ => field.Id
		};
		return raw.TryGetProperty(key, out var native) && native.ValueKind is JsonValueKind.Number or JsonValueKind.String or JsonValueKind.True or JsonValueKind.False
			? new HrOperationalEnumValue(display, native.Clone()) : display;
	}

	private static string EffectiveRange(string from, string to)
	{
		static string Date(string value) => value.Length >= 10 && DateOnly.TryParseExact(value[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date.ToString("dd MMM yyyy", CultureInfo.InvariantCulture) : "-";
		return $"{Date(from)} - {(string.IsNullOrEmpty(to) ? "No end date" : Date(to))}";
	}
	private static string CalendarWeeklyRule(JsonElement row)
	{
		var pattern = row.TryGetProperty("weeklyOffPattern", out var value) ? value.GetString() : null;
		if (string.IsNullOrEmpty(pattern) || pattern == "saturday_sunday") return "Saturday + Sunday Off";
		if (pattern is "sunday" or "sunday_only") return "Sunday Off";
		string[] days = ["Sun", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat"];
		var selected = row.TryGetProperty("customWeeklyOffs", out var custom) && custom.ValueKind == JsonValueKind.Array ? custom.EnumerateArray().Select(day => day.GetInt32()).Where(day => day >= 0 && day <= 6).Distinct().OrderBy(day => day).Select(day => days[day]).ToList() : [];
		return "Custom: " + (selected.Count == 0 ? "None" : string.Join(", ", selected));
	}
	private static string SqaaDomain(JsonElement section)
	{
		var domain = section.TryGetProperty("sqaaDomain", out var value) ? value.ToString() : "2";
		return domain switch { "0" or "CurriculumPedagogyAssessment" => "Curriculum, Pedagogy & Assessment", "1" or "Infrastructure" => "Infrastructure", "2" or "HumanResources" => "Human Resources", "3" or "LeadershipGovernance" => "Leadership & Governance", "4" or "InclusivenessWellBeing" => "Inclusiveness and Well-being", "5" or "BeneficiarySatisfaction" => "Beneficiary Satisfaction", "6" or "ManagementSchoolProcesses" => "Management and School Processes", _ => "SQAAF" };
	}
	private static string ImportAttendanceStatus(JsonElement row)
	{
		if (row.TryGetProperty("statusCode", out var code)) {
			var status = code.ToString();
			if (status is "0" or "Present") return "Present";
			if (status is "1" or "Absent") return "Absent";
			if (status is "2" or "HalfDay") return "HalfDay";
		}
		var text = row.TryGetProperty("status", out var value) ? value.ToString() : "";
		var normalized = string.Concat(text.Where(character => !char.IsWhiteSpace(character) && character is not '_' and not '-')).ToUpperInvariant();
		return normalized switch { "PRESENT" => "Present", "ABSENT" or "FULLDAYLEAVE" => "Absent", "HALFDAY" or "HALFDAYLEAVE" => "HalfDay", _ => "Pending" };
	}
	private static string PayrollIssues(JsonElement row)
	{
		var codes = row.TryGetProperty("issueCodes", out var issues) ? issues.EnumerateArray().Select(issue => issue.GetString() ?? "").ToList() : [];
		if (codes.Count == 0) return "CLEAN";
		// Presentation categories already used by the payroll workbench, not new lock rules.
		string[] critical = ["ESI_COMPONENT_REQUIRED", "PF_MEMBERSHIP_REVIEW_REQUIRED", "PF_ENROLLMENT_REQUIRED", "PF_CONSENT_REQUIRED", "PF_ESTABLISHMENT_NOT_COVERED", "ESI_BASIC_COMPONENT_REQUIRED", "PF_WAGE_BASIS_REQUIRED", "MISSING_SALARY_STRUCTURE", "NO_ATTENDANCE", "NEGATIVE_NET_PAY", "PAYROLL_POLICY_CONFIGURATION", "ESI_ESTABLISHMENT_INACTIVE", "ESI_WAGE_CLASSIFICATION_REQUIRED", "ESI_ENROLLMENT_REVIEW_REQUIRED", "COMPENSATION_REVISION_REQUIRED", "COMPENSATION_TARGET_VARIANCE"];
		return codes.Any(code => Enumerable.Contains(critical, code)) ? "CRITICAL" : "HAS_ISSUES";
	}
	public static HrReportFieldDto Field(HrTableExportColumn column)
	{
		var money = new[] { "fullGrossSalary", "grossSalary", "additionalEarnings", "totalEarnings", "totalDeduction", "netSalary", "previousMonthNetPay", "netPayDelta", "statutoryWages", "employeeContribution", "employerContribution", "wageCeiling", "fromSalary", "toSalary", "taxAmount" };
		var number = new[] { "rowNumber", "employeePercentage", "employerPercentage", "present", "payableDays", "holidayCount", "version", "versionNumber", "ruleCount", "totalDays", "rowCount", "assignedCount", "finalizedCount", "weight", "priority", "documentSize", "totalRows", "validRows", "invalidRows", "amount" };
		return new() { Id = column.Id, Label = column.Label, Type = money.Contains(column.Id) ? "money" : number.Contains(column.Id) ? "number" : column.Id is "dob" or "doi" or "startDate" or "endDate" or "attendanceDate" or "periodStart" or "periodEnd" or "effectiveFrom" ? "date" : column.Id is "submittedAt" or "tokenExpiresAt" or "updatedAt" or "appliedOn" or "creationTime" or "capturedAt" or "importedAt" or "appliedDate" ? "datetime" : "string" };
	}
}
