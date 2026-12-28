using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using Volo.Abp;

namespace ShikshaMitra.HR.Reports;

public static partial class HrReportingEngine
{
	public static HrReportingResult Execute(HrReportDesignDto d, HrReportParametersDto parameters, List<Dictionary<string, object?>> source)
	{
		var dataset = Validate(d);
		if (source.Count > MaximumPopulation) throw new BusinessException(HRErrorCodes.ReportPopulationTooLarge);
		var filters = ResolveFilters(d, parameters);
		var filtered = filters.Conditions.Count == 0 && filters.Groups.Count == 0
			? source : source.Where(x => Matches(x, filters, dataset)).ToList();
		var result = new HrReportingResult { EmployeeIds = filtered.Where(x => x.ContainsKey("__employeeId")).Select(x => x["__employeeId"] is Guid id ? id : Guid.Parse(x["__employeeId"]!.ToString()!)).Distinct().ToList() };
		result.AssignmentIds = filtered.Where(x => x.ContainsKey("__assignmentId")).Select(x => Guid.Parse(x["__assignmentId"]!.ToString()!)).Distinct().ToList();
		result.Warnings = source.SelectMany(x => x.GetValueOrDefault("__warnings") as IEnumerable<string> ?? []).Distinct().ToList();
		if (source.Count == 0) result.Warnings.Add("No source records match this selection.");
		if (d.Chart is { Type: not "none" } chart) result.Chart = BuildChart(filtered, chart);
		var fields = dataset.Fields.ToDictionary(x => x.Id);
		if (d.Layout == "attendanceMatrix") return Matrix(d, parameters, filtered, result);
		if (d.Layout == "salaryComponents") return SalaryComponents(d, fields, filtered, result);
		var rows = filtered;
		if (d.Layout == "summary")
		{
			rows = filtered.GroupBy(row => JsonSerializer.Serialize(d.Groups.Select(f => row.GetValueOrDefault(f)), Json)).Select(group =>
			{
				var row = d.Groups.ToDictionary(f => f, f => group.First().GetValueOrDefault(f));
				row["rowCount"] = group.Count();
				foreach (var summary in d.Summaries) row[summary.Function + "_" + summary.Field] = Aggregate(group, summary.Function, summary.Field);
				return row;
			}).ToList();
			result.Columns = d.Groups.Select(f => fields[f]).Append(HrReportingCatalogue.Field("rowCount", "Rows", "number")).ToList();
			result.Columns.AddRange(d.Summaries.Select(s => HrReportingCatalogue.Field(s.Function + "_" + s.Field, SummaryLabel(s.Function) + " " + fields[s.Field].Label, s.Function is "count" or "distinct" ? "number" : fields[s.Field].Type)));
			result.Totals["rowCount"] = filtered.Count;
			foreach (var s in d.Summaries) result.Totals[s.Function + "_" + s.Field] = Aggregate(filtered, s.Function, s.Field);
		}
		else result.Columns = d.Columns.Select(c => new HrReportFieldDto { Id = c.Field, Label = string.IsNullOrWhiteSpace(c.Label) ? fields[c.Field].Label : c.Label, Type = c.Format == "auto" ? fields[c.Field].Type : c.Format }).ToList();
		foreach (var f in dataset.Fields.Where(x => x.Summarizable && d.Columns.Any(c => c.Field == x.Id))) result.Totals[f.Id] = Aggregate(filtered, "sum", f.Id);
		IOrderedEnumerable<Dictionary<string, object?>>? ordered = null;
		foreach (var sort in d.Sorts)
		{
			Func<Dictionary<string, object?>, object?> key = x => x.GetValueOrDefault(sort.Field);
			ordered = ordered == null ? sort.Direction == "desc" ? rows.OrderByDescending(key, CellComparer.Instance) : rows.OrderBy(key, CellComparer.Instance)
				: sort.Direction == "desc" ? ordered.ThenByDescending(key, CellComparer.Instance) : ordered.ThenBy(key, CellComparer.Instance);
		}
		result.Rows = (ordered?.ToList() ?? rows).Select(row => result.Columns.ToDictionary(c => c.Id, c => row.GetValueOrDefault(c.Id))).ToList();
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
		var values = rows.Select(r => r.GetValueOrDefault(field)).Where(x => x != null).ToList();
		if (function == "count") return rows.Count();
		if (function == "distinct") return values.Select(x => x!.ToString()).Distinct(StringComparer.OrdinalIgnoreCase).Count();
		var numbers = values.Select(x => x is decimal number ? number : decimal.TryParse(Convert.ToString(x, CultureInfo.InvariantCulture), NumberStyles.Number, CultureInfo.InvariantCulture, out var n) ? (decimal?) n : null).Where(x => x.HasValue).Select(x => x!.Value).ToList();
		return numbers.Count == 0 ? null : function == "avg" ? numbers.Average() : numbers.Sum();
	}
	private static HrReportChartPreviewDto BuildChart(List<Dictionary<string, object?>> rows, HrReportChartDefinitionDto c)
	{
		var points = c.Type == "kpi" ? new List<HrReportChartPointDto> { new() { Label = c.Title ?? "Total", Value = Aggregate(rows, c.Function ?? "count", c.ValueField ?? "") ?? 0 } }
			: rows.GroupBy(x => ChartLabel(x.GetValueOrDefault(c.CategoryField!))).Select(g => new HrReportChartPointDto { Label = g.Key, Value = Aggregate(g, c.Function ?? "count", c.ValueField ?? "") ?? 0 }).ToList();
		if (points.Count > 200) throw Invalid("The chart has more than 200 categories. Choose a broader category or narrow the report.");
		if (c.Type == "donut" && points.Any(x => x.Value < 0)) throw Invalid("Donut charts require non-negative values. Choose a bar chart for negative values.");
		return new() { Type = c.Type, Title = c.Title ?? "Summary", Points = c.Type == "line" ? points.OrderBy(x => x.Label).ToList() : points.OrderByDescending(x => x.Value).ToList() };
	}
	private static string ChartLabel(object? value) => value switch { DateOnly date => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), DateTimeOffset date => date.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture), _ => value?.ToString() ?? "Unspecified" };
	private static string SummaryLabel(string function) => function switch { "count" => "Count", "distinct" => "Distinct", "avg" => "Average", _ => "Total" };
	private static HrReportingResult Matrix(HrReportDesignDto d, HrReportParametersDto p, List<Dictionary<string, object?>> rows, HrReportingResult result)
	{
		var start = p.FromDate ?? throw Invalid("Choose a month."); var end = p.ToDate!.Value;
		var fields = HrReportingCatalogue.Datasets().Single(x => x.Id == "attendance").Fields.ToDictionary(x => x.Id);
		var statuses = new[] { "Present", "HalfDay", "Absent", "Approved leave", "Half-day approved leave", "Not recorded", "Missing punch", "Holiday", "Worked on holiday", "Non-working day", "Open day", "Future" };
		result.Columns = d.Columns.Select(x => HrReportingCatalogue.Field(x.Field, string.IsNullOrEmpty(x.Label) ? fields[x.Field].Label : x.Label, "string")).ToList();
		for (var day = start; day <= end; day = day.AddDays(1)) result.Columns.Add(HrReportingCatalogue.Field(day.ToString("yyyy-MM-dd"), day.ToString("dd"), "string"));
		foreach (var name in statuses) result.Columns.Add(HrReportingCatalogue.Field(name, name == "HalfDay" ? "Half day" : name, "number"));
		result.Rows = rows.GroupBy(x => x["employeeId"]).Select(g =>
		{
			var row = d.Columns.ToDictionary(c => c.Field, c => g.First().GetValueOrDefault(c.Field));
			foreach (var day in g) row[((DateOnly) day["attendanceDate"]!).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)] = day["classification"];
			foreach (var name in statuses) row[name] = g.Count(x => Equals(x["classification"], name) || Equals(x["exception"], name));
			return row;
		}).ToList();
		foreach (var name in statuses) result.Totals[name] = Aggregate(result.Rows, "sum", name);
		return result;
	}
	private static HrReportingResult SalaryComponents(HrReportDesignDto d, Dictionary<string, HrReportFieldDto> fields, List<Dictionary<string, object?>> rows, HrReportingResult result)
	{
		var components = rows.SelectMany(x => x.GetValueOrDefault("__components") as List<HrReportingSavedComponent> ?? []).GroupBy(x => x.Key).OrderBy(x => x.First().Label).ToList();
		if (components.Count > 100) throw Invalid("This salary register contains more than 100 components. Narrow the staff selection.");
		result.Columns = d.Columns.Select(c => FieldColumn(c, fields[c.Field])).ToList();
		result.Columns.AddRange(components.Select(x => HrReportingCatalogue.Field(x.Key, x.First().Label, "money")));
		if (components.Any(x => !x.First().HasIdentity)) result.Warnings.Add("Older payroll evidence has no component identifiers. Those columns use exact saved labels and are marked unidentified in their field identity.");
		IEnumerable<Dictionary<string, object?>> ordered = rows;
		IOrderedEnumerable<Dictionary<string, object?>>? sorted = null;
		foreach (var sort in d.Sorts)
			sorted = sorted == null ? sort.Direction == "desc" ? rows.OrderByDescending(x => x.GetValueOrDefault(sort.Field), CellComparer.Instance) : rows.OrderBy(x => x.GetValueOrDefault(sort.Field), CellComparer.Instance)
				: sort.Direction == "desc" ? sorted.ThenByDescending(x => x.GetValueOrDefault(sort.Field), CellComparer.Instance) : sorted.ThenBy(x => x.GetValueOrDefault(sort.Field), CellComparer.Instance);
		result.Rows = (sorted ?? ordered).Select(source =>
		{
			var saved = (source.GetValueOrDefault("__components") as List<HrReportingSavedComponent> ?? []).GroupBy(x => x.Key).ToDictionary(x => x.Key, x => x.Sum(c => c.Amount));
			return result.Columns.ToDictionary(c => c.Id, c => fields.ContainsKey(c.Id) ? source.GetValueOrDefault(c.Id) : saved.TryGetValue(c.Id, out var amount) ? (object) amount : null);
		}).ToList();
		foreach (var f in result.Columns.Where(x => x.Type is "number" or "money")) result.Totals[f.Id] = Aggregate(result.Rows, "sum", f.Id);
		return result;
	}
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
