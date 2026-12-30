using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Linq.Expressions;
using Volo.Abp.Validation;

namespace ShikshaMitra.HR.Payroll.SalaryPayments;

internal static class SalaryPaymentFilters
{
	internal static AbpValidationException InvalidQuery() => new("Choose valid salary payment filters and a page of up to 100 rows.");

	internal static bool RequiresMask(string column) => column is "maskedAccountNumber" or "sheetIssue" or "paymentReference";

	internal static void ValidateExport(SalaryPaymentQueryDto input)
	{
		Validate(input);
		foreach (var filter in input.Filters.Where(x => !RequiresMask(x.Column))) _ = Predicate(filter);
	}

	internal static (string Sort, bool Descending) Validate(SalaryPaymentQueryDto input)
	{
		if (input.Status is not ("all" or "unpaid" or "paid" or "review") ||
			input.MaxResultCount is < 1 or > 100 || input.SkipCount < 0 || input.Search?.Length > 100 ||
			input.Filters is null or { Count: > 40 }) throw InvalidQuery();
		var parts = (input.Sorting ?? "").Split(' ', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
		var sort = parts.FirstOrDefault() ?? "employeeName";
		if (!Allowed(sort) || parts.Length > 2 || parts.Length == 2 && parts[1] is not ("asc" or "desc"))
			throw InvalidQuery();
		foreach (var filter in input.Filters)
		{
			if (filter == null || !Allowed(filter.Column) || string.IsNullOrWhiteSpace(filter.Value) || filter.Value.Length > 200 ||
				(filter.Type == "between") != (filter.Maximum != null)) throw InvalidQuery();
			var valid = filter.Column switch
			{
				"netPay" => filter.Type is "equals" or "lessThan" or "greaterThan" or "between",
				"paidAt" => filter.Type is "equals" or "before" or "after",
				"sheetIssue" => filter.Type == "equals" && SalaryPaymentLabels.Sheets.Contains(filter.Value),
				_ => filter.Type is "equals" or "startsWith" or "endsWith" or "contains"
			};
			if (!valid) throw InvalidQuery();
		}
		return (sort, parts.ElementAtOrDefault(1) == "desc");

		bool Allowed(string column) => column switch
		{
			"employeeName" or "paymentException" or "netPay" => true,
			"paidAt" or "paymentReference" => input.Status is "paid" or "review",
			"maskedAccountNumber" or "sheetIssue" => input.Status == "unpaid",
			_ => false
		};
	}

	// OR within a column, AND across columns. Keep captured constants parameterized.
	internal static Expression<Func<SalaryPaymentIndexRow, bool>> AnyOf(IEnumerable<SalaryPaymentFilter> group)
	{
		var row = Expression.Parameter(typeof(SalaryPaymentIndexRow), "row");
		var body = group.Select(x => (Expression)Expression.Invoke(Predicate(x), row)).Aggregate(Expression.OrElse);
		return Expression.Lambda<Func<SalaryPaymentIndexRow, bool>>(body, row);
	}

	private static Expression<Func<SalaryPaymentIndexRow, bool>> Predicate(SalaryPaymentFilter filter)
	{
		if (filter.Column == "netPay")
		{
			const NumberStyles styles = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint;
			if (!decimal.TryParse(filter.Value, styles, CultureInfo.InvariantCulture, out var value)) throw InvalidQuery();
			if (filter.Type == "between")
			{
				if (!decimal.TryParse(filter.Maximum, styles, CultureInfo.InvariantCulture, out var maximum) || value > maximum)
					throw InvalidQuery();
				return row => row.NetPay >= value && row.NetPay <= maximum;
			}
			return filter.Type switch
			{
				"equals" => row => row.NetPay == value,
				"lessThan" => row => row.NetPay < value,
				_ => row => row.NetPay > value
			};
		}
		if (filter.Column == "paidAt")
		{
			if (!DateTimeOffset.TryParseExact(filter.Value,
				["yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK", "yyyy-MM-dd'T'HH:mm:ssK", "yyyy-MM-dd'T'HH:mmK"],
				CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out var instant) ||
				!(filter.Value.EndsWith('Z') || filter.Value[^6] is '+' or '-') ||
				instant > DateTimeOffset.MaxValue.AddMinutes(-1)) throw InvalidQuery();
			var start = instant.AddTicks(-(instant.Ticks % TimeSpan.TicksPerMinute));
			var end = start.AddMinutes(1);
			return filter.Type switch
			{
				"after" => row => row.PaidAt >= start,
				"before" => row => row.PaidAt < end,
				_ => row => row.PaidAt >= start && row.PaidAt < end
			};
		}

		var name = filter.Column == "employeeName";
		var key = filter.Value.ToLowerInvariant();
		return filter.Type switch
		{
			"equals" => row => (name ? row.Searchable : row.Review).ToLower() == key,
			"startsWith" => row => (name ? row.Searchable : row.Review).ToLower().StartsWith(key),
			"endsWith" => row => (name ? row.Searchable : row.Review).ToLower().EndsWith(key),
			_ => row => (name ? row.Searchable : row.Review).ToLower().Contains(key)
		};
	}
}
