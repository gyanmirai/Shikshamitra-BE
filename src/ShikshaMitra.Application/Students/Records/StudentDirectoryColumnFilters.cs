using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Linq.Expressions;
using Volo.Abp;

namespace ShikshaMitra.Students.Records;

public static class StudentDirectoryColumnFilters
{
	private const string PendingDetailsStatus = "detailsPending";

	internal static bool IsPendingDetails(StudentDirectoryColumnFilterDto filter) =>
		filter.Column == "status" && filter.Operator == "equals" && filter.Value == PendingDetailsStatus;

	public static void Validate(IReadOnlyList<StudentDirectoryColumnFilterDto>? filters, bool allowPendingDetails = true)
	{
		if (filters == null || filters.Count > 20) throw Invalid();
		foreach (var filter in filters)
		{
			if (filter == null) throw Invalid();
			if (filter.Column is "name" or "grNumber" or "classDivision")
			{
				if (!IsValidTextFilter(filter)) throw Invalid();
			}
			else if (filter.Column == "rollNo")
			{
				if (!IsValidRollNumberFilter(filter)) throw Invalid();
			}
			else if (filter.Column == "status")
			{
				if (allowPendingDetails && IsPendingDetails(filter)) continue;
				if (filter.Operator != "equals" || filter.Value is not ("6" or "7" or "8")) throw Invalid();
			}
			else throw Invalid();
		}
	}

	public static IQueryable<StudentDirectoryFilterRow> Apply(IQueryable<StudentDirectoryFilterRow> query,
		IReadOnlyList<StudentDirectoryColumnFilterDto> filters)
	{
		Validate(filters, allowPendingDetails: false);
		foreach (var filter in filters)
		{
			if (filter.Column == "status")
			{
				var status = (StudentLifeCycleStatusEnum)int.Parse(filter.Value!, CultureInfo.InvariantCulture);
				query = query.Where(row => row.Status == status);
			}
			else if (filter.Column == "rollNo")
			{
				TryParseRollNumberFilterValue(filter.Value, out var value);
				query = filter.Operator switch
				{
					"equals" => query.Where(row => row.RollNo == value),
					"greaterThan" => query.Where(row => row.RollNo > value),
					"lessThan" => query.Where(row => row.RollNo < value),
					_ => query.Where(row => row.RollNo >= filter.Min && row.RollNo <= filter.Max)
				};
			}
			else
			{
				var row = Expression.Parameter(typeof(StudentDirectoryFilterRow), "row");
				var field = filter.Column switch { "name" => nameof(StudentDirectoryFilterRow.Name), "grNumber" => nameof(StudentDirectoryFilterRow.GrNumber), _ => nameof(StudentDirectoryFilterRow.ClassDivision) };
				query = ApplyTextFilter(query, Expression.Lambda<Func<StudentDirectoryFilterRow, string>>(Expression.Property(row, field), row), filter);
			}
		}
		return query;
	}

	internal static bool IsValidTextFilter(StudentDirectoryColumnFilterDto filter) =>
		filter.Operator is ("contains" or "equals" or "startsWith" or "endsWith") &&
		!string.IsNullOrWhiteSpace(filter.Value) && filter.Value.Length <= 150;

	internal static bool IsValidRollNumberFilter(StudentDirectoryColumnFilterDto filter) =>
		filter.Operator == "between"
			? filter.Min.HasValue && filter.Max.HasValue && filter.Min <= filter.Max && filter.Min >= int.MinValue && filter.Max <= int.MaxValue
			: filter.Operator is ("equals" or "greaterThan" or "lessThan") && TryParseRollNumberFilterValue(filter.Value, out _);

	internal static bool TryParseRollNumberFilterValue(string? raw, out decimal value) =>
		decimal.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && value >= int.MinValue && value <= int.MaxValue;

	internal static IQueryable<TRow> ApplyTextFilter<TRow>(IQueryable<TRow> query,
		Expression<Func<TRow, string>> selector, StudentDirectoryColumnFilterDto filter)
	{
		var text = Expression.Call(selector.Body, nameof(string.ToLower), Type.EmptyTypes);
		var term = Expression.Constant(filter.Value!.ToLowerInvariant());
		Expression predicate = filter.Operator == "equals" ? Expression.Equal(text, term) :
			Expression.Call(text, filter.Operator switch
			{
				"contains" => nameof(string.Contains),
				"startsWith" => nameof(string.StartsWith),
				_ => nameof(string.EndsWith)
			}, Type.EmptyTypes, term);
		return query.Where(Expression.Lambda<Func<TRow, bool>>(predicate, selector.Parameters));
	}

	private static BusinessException Invalid() => new("Students:Records:InvalidDirectoryFilter");
}

public class StudentDirectoryFilterRow
{
	public Guid StudentId { get; set; }
	public string Name { get; set; } = "";
	public string GrNumber { get; set; } = "";
	public string ClassDivision { get; set; } = "";
	public decimal? RollNo { get; set; }
	public StudentLifeCycleStatusEnum Status { get; set; }
}
