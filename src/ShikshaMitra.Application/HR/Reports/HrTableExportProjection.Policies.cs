using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace ShikshaMitra.HR.Reports;

public static partial class HrTableExportProjection
{
	private readonly partial struct ExportRow
	{
		private object? Assignment(string field) => field switch
		{
			"target" => Get("targetDisplayName") ?? Get("targetKey"),
			"sourceType" => Text("targetType") == "employee" ? "Staff" : "Group",
			"organization" => Strings("targetOrganizationNames", ", "),
			"effective" => EffectiveRange(Text("effectiveFrom"), Text("effectiveTo")),
			"status" => Activity(),
			"reason" => Get("assignmentReason"),
			_ => Get(field)
		};

		private object? Policy(string table, string field) => field switch
		{
			"policyTitle" => Get("policyTitle") ?? Get("name") ?? Get("policyName"),
			"effective" => EffectiveRange(Text("effectiveFrom"), Text("effectiveTo")),
			"weeklyRule" => CalendarWeeklyRule(_row),
			"holidayCount" => Get("holidaySummary.includedCount"),
			"updatedAt" => Get("lastModificationTime") ?? Get("creationTime"),
			"version" => Get("versionNumber") ?? Get("version"),
			"calendar" => Get("workCalendarPolicyName"),
			"integration" => "Per staff attendance",
			"modeOrThresholds" when table == "hr-policy-payroll" => $"{Text("dayCalculationType")} / {Text("saturdayWorkPolicy")}",
			"modeOrThresholds" => AttendanceMode(),
			_ => Get(field)
		};

		private string AttendanceMode() => Text("captureMode") switch
		{
			"manual_status" => "Manual status",
			"manual_with_time" => $"Manual with time / {Text("fullDayThresholdPercentage")}%",
			_ => $"Integrated / {Text("fullDayThresholdPercentage")}%"
		};

		private string LeaveRules(string field)
		{
			var rules = _row.TryGetProperty("rules", out var allRules)
				? allRules.EnumerateArray().Where(rule =>
					!rule.TryGetProperty("isActive", out var active) || active.ValueKind != JsonValueKind.False).ToList()
				: [];

			return field == "controls"
				? Controls(rules)
				: $"{Entitlement(rules, "Paid")}; {Entitlement(rules, "Unpaid")}";
		}

		private static string Controls(List<JsonElement> rules)
		{
			bool Enabled(string name) => rules.Any(rule =>
				rule.TryGetProperty(name, out var enabled) && enabled.ValueKind == JsonValueKind.True);

			var labels = new List<string>();
			if (Enabled("requiresApproval")) labels.Add("Approval");
			if (Enabled("carryForward")) labels.Add("Carry forward");
			if (Enabled("encashmentAllowed")) labels.Add("Encashment");
			return labels.Count > 0 ? string.Join("; ", labels) : "Basic";
		}

		private static string Entitlement(List<JsonElement> rules, string bucket)
		{
			var rule = rules.FirstOrDefault(x => x.GetProperty("paidType").GetString() == bucket);
			if (rule.ValueKind != JsonValueKind.Object) return bucket + ": -";
			if ((rule.TryGetProperty("isUnlimited", out var free) && free.ValueKind == JsonValueKind.True)
				|| rule.GetProperty("entitlementMode").GetString() == "Unlimited")
				return bucket + ": Unlimited";

			return $"{bucket}: {rule.GetProperty("leaveCount")} {rule.GetProperty("accrualPolicyType").GetString()}";
		}
	}
}
