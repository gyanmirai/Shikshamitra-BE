using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace ShikshaMitra.HR.Reports;

public static partial class HrReportingEngine
{
	private sealed class RunningValue(string function)
	{
		private readonly HashSet<string?>? _unique = function == "distinct" ? new(StringComparer.OrdinalIgnoreCase) : null;
		private int _count;
		private decimal _sum;

		public void Add(object? value)
		{
			if (function == "count") { _count++; return; }
			if (value == null) return;
			if (_unique != null) { _unique.Add(value.ToString()); return; }
			if (value is not decimal number && !decimal.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture),
				NumberStyles.Number, CultureInfo.InvariantCulture, out number)) return;
			_count++;
			_sum += number;
		}

		public decimal? Value => function switch
		{
			"count" => _count,
			"distinct" => _unique!.Count,
			_ when _count == 0 => null,
			"avg" => _sum / _count,
			_ => _sum
		};
	}

	// Validation permits zero, one or two dimensions. Preserve typed values, case and nulls.
	private readonly record struct GroupKey(object? First, object? Second);

	private sealed class SummaryGroup(List<HrReportSummaryDto> summaries)
	{
		private readonly RunningValue[] _values = summaries.Select(s => new RunningValue(s.Function)).ToArray();
		private int _count;

		public void Add(Dictionary<string, object?> row)
		{
			_count++;
			for (var i = 0; i < summaries.Count; i++) _values[i].Add(row.GetValueOrDefault(summaries[i].Field));
		}

		public Dictionary<string, object?> Output()
		{
			var row = new Dictionary<string, object?> { ["rowCount"] = _count };
			for (var i = 0; i < summaries.Count; i++)
				row[summaries[i].Function + "_" + summaries[i].Field] = _values[i].Value;
			return row;
		}
	}

	private sealed class ChartValues(HrReportChartDefinitionDto chart)
	{
		private readonly Dictionary<string, RunningValue> _points = [];

		public void Add(Dictionary<string, object?> row)
		{
			var key = chart.Type == "kpi" ? chart.Title ?? "Total" : ChartLabel(row.GetValueOrDefault(chart.CategoryField!));
			if (!_points.TryGetValue(key, out var value))
			{
				if (_points.Count >= 200) throw Invalid("The chart has more than 200 categories. Choose a broader category or narrow the report.");
				_points[key] = value = new RunningValue(chart.Function ?? "count");
			}
			value.Add(row.GetValueOrDefault(chart.ValueField ?? ""));
		}

		public HrReportChartPreviewDto Finish()
		{
			var points = _points.Select(p => new HrReportChartPointDto { Label = p.Key, Value = p.Value.Value ?? 0 }).ToList();
			if (chart.Type == "kpi" && points.Count == 0) points.Add(new() { Label = chart.Title ?? "Total", Value = 0 });
			if (chart.Type == "donut" && points.Any(x => x.Value < 0))
				throw Invalid("Donut charts require non-negative values. Choose a bar chart for negative values.");
			return new() { Type = chart.Type, Title = chart.Title ?? "Summary",
				Points = chart.Type == "line" ? points.OrderBy(x => x.Label).ToList() : points.OrderByDescending(x => x.Value).ToList() };
		}
	}

	private sealed class MatrixRows
	{
		private static readonly string[] Statuses = ["Present", "HalfDay", "Absent", "Approved leave",
			"Half-day approved leave", "Not recorded", "Missing punch", "Holiday", "Worked on holiday",
			"Non-working day", "Open day", "Future"];
		private readonly Dictionary<object, Dictionary<string, object?>> _rows = [];

		public void Add(HrReportDesignDto d, Dictionary<string, object?> day)
		{
			var key = day["employeeId"]!;
			if (!_rows.TryGetValue(key, out var row))
			{
				_rows[key] = row = d.Columns.ToDictionary(c => c.Field, c => day.GetValueOrDefault(c.Field));
				foreach (var name in Statuses) row[name] = 0;
			}
			row[((DateOnly)day["attendanceDate"]!).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)] = day["classification"];
			foreach (var name in Statuses)
				if (Equals(day["classification"], name) || Equals(day["exception"], name)) row[name] = (int)row[name]! + 1;
		}

		public IEnumerable<Dictionary<string, object?>> Finish(HrReportingResult result, HrReportParametersDto p)
		{
			foreach (var field in result.Columns) field.Type = "string";
			for (var day = p.FromDate ?? throw Invalid("Choose a month."); day <= p.ToDate!.Value; day = day.AddDays(1))
				result.Columns.Add(HrReportingCatalogue.Field(day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), day.ToString("dd", CultureInfo.InvariantCulture), "string"));
			foreach (var name in Statuses)
			{
				result.Columns.Add(HrReportingCatalogue.Field(name, name == "HalfDay" ? "Half day" : name, "number"));
				result.Totals[name] = Aggregate(_rows.Values, "sum", name);
			}
			return _rows.Values;
		}
	}
}
