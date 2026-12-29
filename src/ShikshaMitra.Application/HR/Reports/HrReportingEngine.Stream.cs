using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.DataProtection;
using ShikshaMitra.Academic.Reports;
using Volo.Abp;

namespace ShikshaMitra.HR.Reports;

public static partial class HrReportingEngine
{
	// Consume the entire authorized source even for a preview. Only the first 50 output rows are retained.
	internal static async Task<(HrReportingResult Result, int Count)> PreviewAsync(HrReportDesignDto d, HrReportParametersDto p,
		IAsyncEnumerable<Dictionary<string, object?>> source, CancellationToken token = default)
	{
		var result = new HrReportingResult();
		var count = 0;
		await foreach (var row in Stream(d, p, source, result, token))
		{
			if (count < 50) result.Rows.Add(row);
			count++;
		}
		return (result, count);
	}

	internal static IAsyncEnumerable<Dictionary<string, object?>> Stream(HrReportDesignDto d, HrReportParametersDto p,
		IAsyncEnumerable<Dictionary<string, object?>> source, HrReportingResult result, CancellationToken token = default)
	{
		var state = new ReportState(d, p, result);
		async IAsyncEnumerable<Dictionary<string, object?>> Read()
		{
			await foreach (var row in source.WithCancellation(token))
			{
				token.ThrowIfCancellationRequested();
				if (state.Add(row)) yield return row;
			}
			foreach (var row in state.Finish()) yield return row;
		}

		var rows = Read();
		if (d.Layout == "salaryComponents" || (d.Sorts.Count != 0 && d.Layout is "detail" or "summary"))
		{
			// Temporary sort runs can include salary and statutory fields. No key survives this operation.
			var protector = new EphemeralDataProtectionProvider().CreateProtector("ShikshaMitra.HR.ReportSort");
			rows = AcademicReportExternalSort.SortAsync(rows, state.Compare, cancellationToken: token, protector: protector);
		}
		return rows.Select(state.Project);
	}

	private sealed class ReportState
	{
		private readonly HrReportDesignDto _design;
		private readonly HrReportParametersDto _parameters;
		private readonly HrReportingResult _result;
		private readonly HrReportDatasetDto _dataset;
		private readonly HrReportConditionGroupDto _filters;
		private readonly Dictionary<string, HrReportFieldDto> _fields;
		private readonly Dictionary<string, RunningValue> _totals;
		private readonly HashSet<Guid> _staff = [];
		private readonly HashSet<Guid> _assignments = [];
		private readonly HashSet<string> _warnings = [];
		private readonly Dictionary<GroupKey, SummaryGroup> _groups = [];
		private readonly SummaryGroup? _grand;
		private readonly ChartValues? _chart;
		private readonly MatrixRows? _matrix;
		private readonly Dictionary<string, HrReportingSavedComponent> _components = [];
		private int _read;

		public ReportState(HrReportDesignDto d, HrReportParametersDto p, HrReportingResult result)
		{
			_design = d;
			_parameters = p;
			_result = result;
			_dataset = Validate(d);
			_filters = ResolveFilters(d, p);
			_fields = _dataset.Fields.ToDictionary(x => x.Id);
			_totals = _fields.Values.Where(f => f.Summarizable && d.Columns.Any(c => c.Field == f.Id))
				.ToDictionary(f => f.Id, _ => new RunningValue("sum"));
			if (d.Chart is { Type: not "none" } chart) _chart = new(chart);
			if (d.Layout == "attendanceMatrix") _matrix = new();
			if (d.Layout == "summary")
			{
				_grand = new(d.Summaries);
				result.Columns = d.Groups.Select(f => _fields[f]).Append(HrReportingCatalogue.Field("rowCount", "Rows", "number")).ToList();
				result.Columns.AddRange(d.Summaries.Select(s => HrReportingCatalogue.Field(s.Function + "_" + s.Field,
					SummaryLabel(s.Function) + " " + _fields[s.Field].Label, s.Function is "count" or "distinct" ? "number" : _fields[s.Field].Type)));
			}
			else result.Columns = d.Columns.Select(c => FieldColumn(c, _fields[c.Field])).ToList();
		}

		// The last employee can introduce another column. Project only after all sort runs have been written.
		private void AddComponents(Dictionary<string, object?> row)
		{
			if (row.GetValueOrDefault("__components") is not List<HrReportingSavedComponent> saved) return;
			foreach (var group in saved.GroupBy(c => c.Key))
			{
				if (_components.TryAdd(group.Key, group.First()))
				{
					if (_components.Count > 100) throw Invalid("This salary register contains more than 100 components. Narrow the staff selection.");
					_totals[group.Key] = new("sum");
				}
				row[group.Key] = group.Sum(c => c.Amount);
			}
		}

		public bool Add(Dictionary<string, object?> row)
		{
			if (++_read > MaximumPopulation) throw new BusinessException(HRErrorCodes.ReportPopulationTooLarge);
			if (row.GetValueOrDefault("__warnings") is IEnumerable<string> warnings) _warnings.UnionWith(warnings);
			if ((_filters.Conditions.Count != 0 || _filters.Groups.Count != 0) && !Matches(row, _filters, _dataset)) return false;
			if (row.TryGetValue("__employeeId", out var employee)) _staff.Add(employee is Guid id ? id : Guid.Parse(employee!.ToString()!));
			if (row.TryGetValue("__assignmentId", out var assignment)) _assignments.Add(Guid.Parse(assignment!.ToString()!));
			_chart?.Add(row);
			if (_matrix != null) { _matrix.Add(_design, row); return false; }
			if (_design.Layout == "salaryComponents") AddComponents(row);
			foreach (var (name, total) in _totals) total.Add(row.GetValueOrDefault(name));
			if (_grand == null) return true;
			var fields = _design.Groups;
			var key = new GroupKey(fields.Count > 0 ? row.GetValueOrDefault(fields[0]) : null,
				fields.Count > 1 ? row.GetValueOrDefault(fields[1]) : null);
			if (!_groups.TryGetValue(key, out var group)) _groups[key] = group = new(_design.Summaries);
			group.Add(row);
			_grand.Add(row);
			return false;
		}

		public IEnumerable<Dictionary<string, object?>> Finish()
		{
			_result.EmployeeIds = [.. _staff];
			_result.AssignmentIds = [.. _assignments];
			_result.Chart = _chart?.Finish();
			_result.Warnings = [.. _warnings];
			if (_read == 0) _result.Warnings.Add("No source records match this selection.");
			if (_matrix != null) return _matrix.Finish(_result, _parameters);
			if (_design.Layout == "salaryComponents")
			{
				_result.Columns.AddRange(_components.Values.OrderBy(c => c.Label).Select(c => HrReportingCatalogue.Field(c.Key, c.Label, "money")));
				if (_components.Values.Any(c => !c.HasIdentity))
					_result.Warnings.Add("Older payroll evidence has no component identifiers. Those columns use exact saved labels and are marked unidentified in their field identity.");
			}
			foreach (var (name, total) in _totals) _result.Totals[name] = total.Value;
			if (_grand == null) return [];
			foreach (var (name, value) in _grand.Output()) _result.Totals[name] = value == null ? null : Convert.ToDecimal(value);
			return _groups.Select(pair =>
			{
				var row = pair.Value.Output();
				if (_design.Groups.Count > 0) row[_design.Groups[0]] = pair.Key.First;
				if (_design.Groups.Count > 1) row[_design.Groups[1]] = pair.Key.Second;
				return row;
			});
		}

		public Dictionary<string, object?> Project(Dictionary<string, object?> row) =>
			_design.Layout is "detail" or "salaryComponents" ? _result.Columns.ToDictionary(c => c.Id, c => row.GetValueOrDefault(c.Id)) : row;

		public int Compare(Dictionary<string, object?> left, Dictionary<string, object?> right)
		{
			foreach (var sort in _design.Sorts)
			{
				var order = CellComparer.Instance.Compare(Cell(left, sort.Field), Cell(right, sort.Field));
				if (order != 0) return sort.Direction == "desc" ? -order : order;
			}
			return 0;
		}

		// The external merge reads JSON values back from disk. Compare numbers and instants as their native types.
		private object? Cell(Dictionary<string, object?> row, string name)
		{
			var value = row.GetValueOrDefault(name);
			if (value is not JsonElement json) return value;
			if (json.ValueKind == JsonValueKind.Number) return json.GetDecimal();
			if (json.ValueKind != JsonValueKind.String) return json.ToString();
			return _fields.GetValueOrDefault(name)?.Type switch
			{
				"datetime" => json.GetDateTimeOffset(),
				"date" => DateOnly.Parse(json.GetString()!, System.Globalization.CultureInfo.InvariantCulture),
				_ => json.GetString()
			};
		}
	}
}
