using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using Volo.Abp.Domain.Services;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public class AdmissionWorkflowConditionEvaluator : DomainService
{
	public bool Evaluate(string? conditionRuleJson, IReadOnlyDictionary<string, string> values)
	{
		if (string.IsNullOrWhiteSpace(conditionRuleJson)) return true;
		using var document = JsonDocument.Parse(conditionRuleJson);
		return EvaluateNode(document.RootElement, values);
	}

	/// <summary>Evaluates published form rules against the values exposed by the retained Registration profile.</summary>
	public bool EvaluateProfileRule(string? ruleJson, IReadOnlyDictionary<string, string> values)
	{
		if (string.IsNullOrEmpty(ruleJson)) return true;
		try
		{
			using var document = JsonDocument.Parse(ruleJson);
			return EvaluateNode(document.RootElement, values, profile: true);
		}
		catch (Exception exception) when (exception is JsonException or InvalidOperationException or KeyNotFoundException)
		{
			return false;
		}
	}

	private static bool EvaluateNode(JsonElement node, IReadOnlyDictionary<string, string> values, bool profile = false)
	{
		if (profile && node.ValueKind != JsonValueKind.Object) return node.ValueKind != JsonValueKind.Array;
		var operation = profile && !node.TryGetProperty("operator", out _) ? string.Empty : node.GetProperty("operator").GetString() ?? string.Empty;
		if (node.TryGetProperty("conditions", out var conditions) && (!profile || conditions.ValueKind == JsonValueKind.Array))
		{
			var results = conditions.EnumerateArray().Select(condition => EvaluateNode(condition, values, profile));
			return operation.Equals("ANY", StringComparison.OrdinalIgnoreCase)
				? results.Any(result => result)
				: results.All(result => result);
		}

		var field = profile && !node.TryGetProperty("field", out _) ? string.Empty : node.GetProperty("field").GetString() ?? string.Empty;
		var current = values.GetValueOrDefault(field, string.Empty);
		var expected = node.TryGetProperty("value", out var expectedNode) ? ReadValue(expectedNode, profile) : string.Empty;
		return operation.ToLowerInvariant() switch
		{
			"equals" => Equal(current, expected, profile),
			"notequals" => !Equal(current, expected, profile),
			"contains" => current.Contains(expected, StringComparison.OrdinalIgnoreCase),
			"notcontains" => !current.Contains(expected, StringComparison.OrdinalIgnoreCase),
			"startswith" => current.StartsWith(expected, StringComparison.OrdinalIgnoreCase),
			"endswith" => current.EndsWith(expected, StringComparison.OrdinalIgnoreCase),
			"isempty" => string.IsNullOrWhiteSpace(current),
			"isnotempty" => !string.IsNullOrWhiteSpace(current),
			"greaterthan" => CompareNumbers(current, expected, profile, comparison => comparison > 0),
			"greaterthanorequal" => CompareNumbers(current, expected, profile, comparison => comparison >= 0),
			"lessthan" => CompareNumbers(current, expected, profile, comparison => comparison < 0),
			"lessthanorequal" => CompareNumbers(current, expected, profile, comparison => comparison <= 0),
			"in" => ReadCollection(node, profile).Any(item => Equal(current, item, profile)),
			"notin" => !ReadCollection(node, profile).Any(item => Equal(current, item, profile)),
			_ => false
		};
	}

	private static bool Equal(string current, string expected, bool profile) => profile
		? CultureInfo.InvariantCulture.CompareInfo.Compare(current, expected, CompareOptions.IgnoreCase) == 0
		: string.Equals(current, expected, StringComparison.OrdinalIgnoreCase);

	private static string ReadValue(JsonElement value, bool profile)
	{
		if (!profile) return value.ValueKind == JsonValueKind.String ? value.GetString() ?? string.Empty : value.ToString();
		return value.ValueKind switch
		{
			JsonValueKind.String => RemoveOuterQuotes(value.GetString() ?? string.Empty),
			JsonValueKind.Null or JsonValueKind.Undefined => string.Empty,
			JsonValueKind.Array => string.Join(',', value.EnumerateArray().Select(item => ReadValue(item, true))),
			JsonValueKind.Object => "[object Object]",
			_ => value.GetRawText()
		};
	}

	private static string RemoveOuterQuotes(string value)
	{
		if (value.StartsWith('"')) value = value[1..];
		return value.EndsWith('"') ? value[..^1] : value;
	}

	private static IEnumerable<string> ReadCollection(JsonElement node, bool profile)
	{
		var value = profile && !node.TryGetProperty("value", out _) ? default : node.GetProperty("value");
		return value.ValueKind == JsonValueKind.Array
			? value.EnumerateArray().Select(item => ReadValue(item, profile))
			: ReadValue(value, profile).Split(',', profile ? StringSplitOptions.TrimEntries : StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
	}

	private static bool CompareNumbers(string left, string right, bool profile, Func<int, bool> compare)
	{
		if (!profile)
			return decimal.TryParse(left, NumberStyles.Number, CultureInfo.InvariantCulture, out var leftNumber) &&
				decimal.TryParse(right, NumberStyles.Number, CultureInfo.InvariantCulture, out var rightNumber) && compare(leftNumber.CompareTo(rightNumber));
		// A blank rule operand is numerically zero in the Registration profile. Other non-numbers cannot match.
		var leftValue = ProfileNumber(left);
		var rightValue = ProfileNumber(right);
		return double.IsFinite(leftValue) && double.IsFinite(rightValue) && compare(leftValue.CompareTo(rightValue));
	}

	private static double ProfileNumber(string value) => string.IsNullOrWhiteSpace(value) ? 0 :
		double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : double.NaN;
}
