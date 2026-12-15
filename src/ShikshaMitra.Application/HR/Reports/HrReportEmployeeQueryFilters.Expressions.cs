using ShikshaMitra.HR.Employees;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Linq.Dynamic.Core;
using System.Linq.Expressions;
namespace ShikshaMitra.HR.Reports;

internal static partial class HrReportEmployeeQueryFilters
{
	private static IQueryable<Employee> ApplyStringCondition(IQueryable<Employee> query, Expression<Func<Employee, string?>> selector, HrReportFilterConditionDto condition)
	{
		var value = condition.Value ?? string.Empty;
		if (condition.Operator == HrReportFilterOperator.Contains)
		{
			return query.Where(BuildStringContains(selector, value));
		}

		if (condition.Operator == HrReportFilterOperator.In)
		{
			var values = GetConditionValues(condition);
			return values.Count == 0 ? query : query.Where(BuildStringIn(selector, values));
		}

		return query.Where(BuildStringEquals(selector, value));
	}

	private static IQueryable<Employee> ApplyEnumCondition<TEnum>(IQueryable<Employee> query, Expression<Func<Employee, TEnum?>> selector, HrReportFilterConditionDto condition)
		where TEnum : struct, Enum
	{
		var values = condition.Operator == HrReportFilterOperator.In ? GetConditionValues(condition) : [condition.Value ?? string.Empty];
		var parsed = values
			.Select(value => Enum.TryParse<TEnum>(value, true, out var result) ? result : (TEnum?)null)
			.Where(value => value.HasValue)
			.Select(value => value!.Value)
			.ToList();
		return parsed.Count == 0 ? query : query.Where(BuildNullableEnumIn(selector, parsed));
	}

	private static List<string> GetConditionValues(HrReportFilterConditionDto condition)
	{
		var values = (condition.Values ?? [])
			.Where(x => !string.IsNullOrWhiteSpace(x))
			.Select(x => x.Trim())
			.Distinct(StringComparer.OrdinalIgnoreCase)
			.ToList();
		if (values.Count == 0 && !string.IsNullOrWhiteSpace(condition.Value))
		{
			values.Add(condition.Value.Trim());
		}

		return values;
	}

	private static IQueryable<Employee> ApplyDateOnlyCondition(IQueryable<Employee> query, Expression<Func<Employee, DateOnly?>> selector, HrReportFilterConditionDto condition)
	{
		if (!DateOnly.TryParse(condition.Value, CultureInfo.InvariantCulture, out var date))
		{
			return query;
		}

		return condition.Operator switch
		{
			HrReportFilterOperator.GreaterThanOrEqual => query.Where(BuildNullableDateComparison(selector, date, true)),
			HrReportFilterOperator.LessThanOrEqual => query.Where(BuildNullableDateComparison(selector, date, false)),
			_ => query.Where(BuildNullableDateEquals(selector, date))
		};
	}

	private static Expression<Func<Employee, bool>> BuildStringContains(Expression<Func<Employee, string?>> selector, string value)
	{
		var actual = Expression.Coalesce(selector.Body, Expression.Constant(string.Empty));
		var contains = Expression.Call(actual, nameof(string.Contains), Type.EmptyTypes, Expression.Constant(value));
		return Expression.Lambda<Func<Employee, bool>>(contains, selector.Parameters);
	}

	private static Expression<Func<Employee, bool>> BuildStringEquals(Expression<Func<Employee, string?>> selector, string value)
	{
		var actual = Expression.Coalesce(selector.Body, Expression.Constant(string.Empty));
		var equals = Expression.Equal(actual, Expression.Constant(value));
		return Expression.Lambda<Func<Employee, bool>>(equals, selector.Parameters);
	}

	private static Expression<Func<Employee, bool>> BuildStringIn(Expression<Func<Employee, string?>> selector, List<string> values)
	{
		var contains = Expression.Call(
			Expression.Constant(values),
			nameof(List<string>.Contains),
			Type.EmptyTypes,
			Expression.Coalesce(selector.Body, Expression.Constant(string.Empty)));
		return Expression.Lambda<Func<Employee, bool>>(contains, selector.Parameters);
	}

	private static Expression<Func<Employee, bool>> BuildNullableEnumIn<TEnum>(Expression<Func<Employee, TEnum?>> selector, List<TEnum> values)
		where TEnum : struct, Enum
	{
		var hasValue = Expression.Property(selector.Body, nameof(Nullable<TEnum>.HasValue));
		var actual = Expression.Property(selector.Body, nameof(Nullable<TEnum>.Value));
		var contains = Expression.Call(Expression.Constant(values), nameof(List<TEnum>.Contains), Type.EmptyTypes, actual);
		return Expression.Lambda<Func<Employee, bool>>(Expression.AndAlso(hasValue, contains), selector.Parameters);
	}

	private static Expression<Func<Employee, bool>> BuildNullableDateEquals(Expression<Func<Employee, DateOnly?>> selector, DateOnly value)
	{
		var hasValue = Expression.Property(selector.Body, nameof(Nullable<DateOnly>.HasValue));
		var actual = Expression.Property(selector.Body, nameof(Nullable<DateOnly>.Value));
		var comparison = Expression.Equal(actual, Expression.Constant(value));
		return Expression.Lambda<Func<Employee, bool>>(Expression.AndAlso(hasValue, comparison), selector.Parameters);
	}

	private static IQueryable<Employee> ApplyNullableDateRange(IQueryable<Employee> query, HrReportFilterDto filters, Expression<Func<Employee, DateOnly?>> selector)
	{
		if (filters.FromDate.HasValue)
		{
			query = query.Where(BuildNullableDateComparison(selector, filters.FromDate.Value, true));
		}

		if (filters.ToDate.HasValue)
		{
			query = query.Where(BuildNullableDateComparison(selector, filters.ToDate.Value, false));
		}

		return query;
	}

	private static Expression<Func<Employee, bool>> BuildNullableDateComparison(Expression<Func<Employee, DateOnly?>> selector, DateOnly value, bool gte)
	{
		var hasValue = Expression.Property(selector.Body, nameof(Nullable<DateOnly>.HasValue));
		var actual = Expression.Property(selector.Body, nameof(Nullable<DateOnly>.Value));
		var comparison = gte
			? Expression.GreaterThanOrEqual(actual, Expression.Constant(value))
			: Expression.LessThanOrEqual(actual, Expression.Constant(value));
		return Expression.Lambda<Func<Employee, bool>>(Expression.AndAlso(hasValue, comparison), selector.Parameters);
	}
}
