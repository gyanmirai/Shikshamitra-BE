using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Volo.Abp;

namespace ShikshaMitra.HR.Reports;

public static partial class HrReportingEngine
{
	public static HrReportingResult Execute(HrReportDesignDto d, HrReportParametersDto parameters, List<Dictionary<string, object?>> source)
	{
		var result = new HrReportingResult();
		var state = new ReportState(d, parameters, result);
		var rows = source.Where(state.Add).ToList().Concat(state.Finish());
		if (d.Layout == "salaryComponents" || (d.Sorts.Count != 0 && d.Layout is "detail" or "summary"))
			rows = rows.OrderBy(x => x, Comparer<Dictionary<string, object?>>.Create(state.Compare));
		result.Rows = rows.Select(state.Project).ToList();
		return result;
	}
	private static bool Matches(Dictionary<string, object?> row, HrReportConditionGroupDto group, HrReportDatasetDto dataset)
	{
		var tests = group.Conditions.Select(c => MatchesCondition(row, c, dataset)).Concat(group.Groups.Select(g => Matches(row, g, dataset))).ToList();
		return tests.Count == 0 || (group.Match == "all" ? tests.All(x => x) : tests.Any(x => x));
	}
	private static HrReportConditionGroupDto ResolveFilters(HrReportDesignDto d, HrReportParametersDto p)
	{
		var exposed = new HashSet<string>();
		HrReportConditionGroupDto Resolve(HrReportConditionGroupDto group, string path) => new()
		{
			Match = group.Match,
			Conditions = group.Conditions.Select((c, i) =>
			{
				if (!c.AskWhenGenerating) return c;
				var key = path + "." + i; exposed.Add(key);
				var supplied = p.FilterValues.GetValueOrDefault(key);
				var resolved = new HrReportFilterConditionDto { Field = c.Field, Operator = c.Operator, Value = supplied?.Value ?? c.Value, Values = supplied?.Values ?? c.Values };
				p.FilterValues[key] = new() { Value = resolved.Value, Values = resolved.Values };
				return resolved;
			}).ToList(),
			Groups = group.Groups.Select((g, i) => Resolve(g, path + ".g" + i)).ToList()
		};
		var result = Resolve(d.Filters, "filters");
		if (p.FilterValues.Keys.Any(key => !exposed.Contains(key))) throw Invalid("The template does not expose this filter parameter.");
		ValidateGroup(result, HrReportingCatalogue.Datasets().Single(x => x.Id == d.DataSource).Fields.ToDictionary(x => x.Id), 0);
		return result;
	}
	private static bool MatchesCondition(Dictionary<string, object?> row, HrReportFilterConditionDto c, HrReportDatasetDto dataset)
	{
		var actual = row.GetValueOrDefault(c.Field); var empty = actual == null || string.IsNullOrEmpty(actual.ToString());
		if (c.Operator == "empty") return empty;
		if (c.Operator == "notEmpty") return !empty;
		if (empty) return false;
		var type = dataset.Fields.Single(x => x.Id == c.Field).Type;
		var expected = Parse(c.Value, type);
		var compare = CellComparer.Instance.Compare(actual, expected);
		return c.Operator switch
		{
			"equals" => compare == 0,
			"notEquals" => compare != 0,
			"contains" => actual!.ToString()!.Contains(c.Value ?? "", StringComparison.OrdinalIgnoreCase),
			"gte" => compare >= 0,
			"lte" => compare <= 0,
			"gt" => compare > 0,
			"lt" => compare < 0,
			"in" => (c.Values ?? []).Any(x => CellComparer.Instance.Compare(actual, Parse(x, type)) == 0),
			"notIn" => (c.Values ?? []).All(x => CellComparer.Instance.Compare(actual, Parse(x, type)) != 0),
			"between" => CellComparer.Instance.Compare(actual, Parse(c.Values![0], type)) >= 0 && CellComparer.Instance.Compare(actual, Parse(c.Values[1], type)) <= 0,
			_ => false
		};
	}
	public static object? Parse(string? raw, string type, bool strict = false)
	{
		if (string.IsNullOrWhiteSpace(raw)) return null;
		if (type is "number" or "money") { if (decimal.TryParse(raw, NumberStyles.Number, CultureInfo.InvariantCulture, out var n)) return n; }
		else if (type == "date") { if (DateOnly.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) return date; }
		else if (type == "datetime")
		{
			if (strict && !raw.EndsWith("Z", StringComparison.OrdinalIgnoreCase) && !System.Text.RegularExpressions.Regex.IsMatch(raw, @"[+-]\d{2}:\d{2}$")) throw Invalid("Enter UTC or an explicit offset for date/time filter values.");
			if (DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dt)) return dt;
		}
		else if (type == "boolean") { if (bool.TryParse(raw, out var b)) return b; if (raw is "Yes" or "No") return raw == "Yes"; }
		else return raw;
		if (strict) throw Invalid("Enter a valid " + type + " filter value.");
		return null;
	}
	private static decimal? Aggregate(IEnumerable<Dictionary<string, object?>> rows, string function, string field)
	{
		var aggregate = new RunningValue(function);
		foreach (var row in rows) aggregate.Add(row.GetValueOrDefault(field));
		return aggregate.Value;
	}
	private static string ChartLabel(object? value) => value switch { DateOnly date => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), DateTimeOffset date => date.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture), _ => value?.ToString() ?? "Unspecified" };
	private static string SummaryLabel(string function) => function switch { "count" => "Count", "distinct" => "Distinct", "avg" => "Average", _ => "Total" };
	private static HrReportFieldDto FieldColumn(HrReportDisplayColumnDto c, HrReportFieldDto field) => new() { Id = c.Field, Label = string.IsNullOrWhiteSpace(c.Label) ? field.Label : c.Label, Type = c.Format == "auto" ? field.Type : c.Format };
	private sealed class CellComparer : IComparer<object?>
	{
		public static readonly CellComparer Instance = new();
		public int Compare(object? x, object? y)
		{
			if (x == null) return y == null ? 0 : -1; if (y == null) return 1;
			if (x is decimal a && y is decimal b) return a.CompareTo(b);
			if (x is int or long or decimal && y is int or long or decimal) return Convert.ToDecimal(x, CultureInfo.InvariantCulture).CompareTo(Convert.ToDecimal(y, CultureInfo.InvariantCulture));
			if (x is DateOnly da && y is DateOnly db) return da.CompareTo(db);
			if (x is DateTimeOffset ta && y is DateTimeOffset tb) return ta.CompareTo(tb);
			return string.Compare(Convert.ToString(x, CultureInfo.InvariantCulture), Convert.ToString(y, CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase);
		}
	}
}
