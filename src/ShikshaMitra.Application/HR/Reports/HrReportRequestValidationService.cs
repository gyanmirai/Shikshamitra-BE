using System;
using System.Collections.Generic;
using System.Linq;
using Volo.Abp;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.HR.Reports;

public partial class HrReportRequestValidationService : ITransientDependency
{
	private static readonly HashSet<string> AllowedSortDirections = new(StringComparer.OrdinalIgnoreCase)
	{
		"asc",
		"desc"
	};

	private static readonly HashSet<string> AllowedSummaryFunctions = new(StringComparer.OrdinalIgnoreCase)
	{
		HrReportSummaryFunction.Count,
		HrReportSummaryFunction.Sum,
		HrReportSummaryFunction.Average
	};

	private static readonly HashSet<string> AllowedChartTypes = new(StringComparer.OrdinalIgnoreCase)
	{
		HrReportChartType.None,
		HrReportChartType.Kpi,
		HrReportChartType.Bar,
		HrReportChartType.Line,
		HrReportChartType.Donut
	};

	public void Validate(HrReportRequestDto input)
	{
		HrReportRequestProcessor.Normalize(input, exportAllRows: false);
		PayrollIssuedReportBoundary.EnsureLegacyPayslipRequest(input);
		CanonicalizeEnumLikeValues(input);
		var source = ResolveSource(input);
		var metadata = HrReportCatalog.GetSource(source);
		var fields = metadata.Fields.ToDictionary(x => x.Id, StringComparer.OrdinalIgnoreCase);
		var generatedFields = BuildGeneratedFields(input);
		var errors = new List<string>();

		ValidateColumns(input.Columns, fields, generatedFields, errors);
		ValidateSorts(input.Sorts, fields, generatedFields, errors);
		ValidateGroups(input.Groups, fields, errors);
		ValidateSummaries(input.Summaries, fields, errors);
		ValidateFilters(input.Filters, fields, errors);
		ValidateChart(input, fields, errors);

		if (errors.Count > 0)
		{
			throw new BusinessException(HRErrorCodes.ReportRequestInvalid)
				.WithData("dataSource", metadata.Id)
				.WithData("errors", string.Join("; ", errors.Distinct(StringComparer.OrdinalIgnoreCase)));
		}
	}

	private static void CanonicalizeEnumLikeValues(HrReportRequestDto input)
	{
		foreach (var sort in input.Sorts ?? [])
		{
			sort.Direction = CanonicalizeToken(sort.Direction);
		}

		foreach (var summary in input.Summaries ?? [])
		{
			summary.Function = CanonicalizeToken(summary.Function);
		}

		if (input.Chart != null)
		{
			input.Chart.Type = CanonicalizeToken(input.Chart.Type);
			if (!string.IsNullOrWhiteSpace(input.Chart.Function))
			{
				input.Chart.Function = CanonicalizeToken(input.Chart.Function);
			}
		}

		foreach (var condition in input.Filters.Conditions ?? [])
		{
			condition.Operator = CanonicalizeToken(condition.Operator);
		}
	}

	private static string CanonicalizeToken(string? value) =>
		string.IsNullOrWhiteSpace(value) ? string.Empty : value.Trim().ToLowerInvariant();

	private static void ValidateColumns(
		IEnumerable<string>? columns,
		IReadOnlyDictionary<string, HrReportFieldDto> fields,
		IReadOnlySet<string> generatedFields,
		List<string> errors)
	{
		foreach (var column in columns ?? [])
		{
			if (!fields.ContainsKey(column) && !generatedFields.Contains(column))
			{
				errors.Add($"Unknown column '{column}'.");
			}
		}
	}

	private static void ValidateSorts(
		IEnumerable<HrReportSortDto>? sorts,
		IReadOnlyDictionary<string, HrReportFieldDto> fields,
		IReadOnlySet<string> generatedFields,
		List<string> errors)
	{
		foreach (var sort in sorts ?? [])
		{
			if (!AllowedSortDirections.Contains(sort.Direction))
			{
				errors.Add($"Sort direction '{sort.Direction}' is not valid for field '{sort.Field}'.");
			}

			if (generatedFields.Contains(sort.Field))
			{
				continue;
			}

			if (!TryGetField(fields, sort.Field, out var field))
			{
				errors.Add($"Unknown sort field '{sort.Field}'.");
			}
			else if (!field.Sortable)
			{
				errors.Add($"Field '{sort.Field}' cannot be sorted.");
			}
		}
	}

	private static IReadOnlySet<string> BuildGeneratedFields(HrReportRequestDto input)
	{
		var fields = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		if (input.Groups is { Count: > 0 })
		{
			fields.Add("rowCount");
		}

		foreach (var summary in input.Summaries ?? [])
		{
			if (!string.IsNullOrWhiteSpace(summary.Field))
			{
				fields.Add($"{summary.Function}_{summary.Field}");
			}
		}

		return fields;
	}

	private static void ValidateGroups(
		IEnumerable<string>? groups,
		IReadOnlyDictionary<string, HrReportFieldDto> fields,
		List<string> errors)
	{
		foreach (var group in groups ?? [])
		{
			if (!TryGetField(fields, group, out var field))
			{
				errors.Add($"Unknown group field '{group}'.");
			}
			else if (!field.Groupable)
			{
				errors.Add($"Field '{group}' cannot be grouped.");
			}
		}
	}
}
