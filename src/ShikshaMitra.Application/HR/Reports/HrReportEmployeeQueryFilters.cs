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
	public static IQueryable<Employee> ApplyConditionFilters(IQueryable<Employee> query, List<HrReportFilterConditionDto>? conditions)
	{
		if (conditions == null || conditions.Count == 0)
		{
			return query;
		}
		foreach (var condition in conditions.Where(x => !string.IsNullOrWhiteSpace(x.Field)))
		{
			query = condition.Field switch
			{
				"employeeCode" => ApplyStringCondition(query, e => e.EmployeeCode, condition),
				"employeeName" => ApplyStringCondition(query, e => e.FirstName + " " + e.LastName, condition),
				"department" => ApplyStringCondition(query, e => e.Department, condition),
				"designation" => ApplyStringCondition(query, e => e.Designation, condition),
				"mobileNo" => ApplyStringCondition(query, e => e.MobileNo, condition),
				"email" => ApplyStringCondition(query, e => e.Email, condition),
				"status" => ApplyEnumCondition(query, e => e.EmployeeStatusType, condition),
				"gender" => ApplyEnumCondition(query, e => e.GenderType, condition),
				"dateOfJoining" => ApplyDateOnlyCondition(query, e => e.DateOfJoining, condition),
				"dateOfBirth" => ApplyDateOnlyCondition(query, e => e.DateOfBirth, condition),
				_ => query
			};
		}
		return query;
	}
	public static IQueryable<Employee> ApplySorts(IQueryable<Employee> query, List<HrReportSortDto>? sorts)
	{
		var firstSort = sorts?.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x.Field));
		if (firstSort == null)
		{
			return query.OrderBy(e => e.EmployeeCode);
		}
		var desc = string.Equals(firstSort.Direction, "desc", StringComparison.OrdinalIgnoreCase);
		return firstSort.Field switch
		{
			"employeeName" => desc ? query.OrderByDescending(e => e.FirstName).ThenByDescending(e => e.LastName) : query.OrderBy(e => e.FirstName).ThenBy(e => e.LastName),
			"department" => desc ? query.OrderByDescending(e => e.Department).ThenBy(e => e.EmployeeCode) : query.OrderBy(e => e.Department).ThenBy(e => e.EmployeeCode),
			"designation" => desc ? query.OrderByDescending(e => e.Designation).ThenBy(e => e.EmployeeCode) : query.OrderBy(e => e.Designation).ThenBy(e => e.EmployeeCode),
			"status" => desc ? query.OrderByDescending(e => e.EmployeeStatusType).ThenBy(e => e.EmployeeCode) : query.OrderBy(e => e.EmployeeStatusType).ThenBy(e => e.EmployeeCode),
			"gender" => desc ? query.OrderByDescending(e => e.GenderType).ThenBy(e => e.EmployeeCode) : query.OrderBy(e => e.GenderType).ThenBy(e => e.EmployeeCode),
			"dateOfJoining" => desc ? query.OrderByDescending(e => e.DateOfJoining).ThenBy(e => e.EmployeeCode) : query.OrderBy(e => e.DateOfJoining).ThenBy(e => e.EmployeeCode),
			"dateOfBirth" => desc ? query.OrderByDescending(e => e.DateOfBirth).ThenBy(e => e.EmployeeCode) : query.OrderBy(e => e.DateOfBirth).ThenBy(e => e.EmployeeCode),
			"email" => desc ? query.OrderByDescending(e => e.Email).ThenBy(e => e.EmployeeCode) : query.OrderBy(e => e.Email).ThenBy(e => e.EmployeeCode),
			"mobileNo" => desc ? query.OrderByDescending(e => e.MobileNo).ThenBy(e => e.EmployeeCode) : query.OrderBy(e => e.MobileNo).ThenBy(e => e.EmployeeCode),
			_ => desc ? query.OrderByDescending(e => e.EmployeeCode) : query.OrderBy(e => e.EmployeeCode)
		};
	}
	public static IQueryable<T> ApplyGroupSorts<T>(IQueryable<T> query, List<HrReportSortDto>? sorts, string groupField)
	{
		var firstSort = sorts?.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x.Field));
		if (firstSort == null)
		{
			return query.OrderBy("RowCount descending, Label ascending");
		}
		var desc = string.Equals(firstSort.Direction, "desc", StringComparison.OrdinalIgnoreCase);
		if (firstSort.Field == "rowCount")
		{
			return query.OrderBy($"RowCount {(desc ? "descending" : "ascending")}, Label ascending");
		}
		return firstSort.Field == groupField
			? query.OrderBy($"Label {(desc ? "descending" : "ascending")}")
			: query.OrderBy("RowCount descending, Label ascending");
	}
	public static IQueryable<Employee> ApplyDateRange(IQueryable<Employee> query, HrReportFilterDto filters)
	{
		if (!filters.FromDate.HasValue && !filters.ToDate.HasValue)
		{
			return query;
		}

		var dateField = string.IsNullOrWhiteSpace(filters.DateField) ? "dateOfJoining" : filters.DateField;
		return dateField switch
		{
			"dateOfBirth" => ApplyNullableDateRange(query, filters, e => e.DateOfBirth),
			_ => ApplyNullableDateRange(query, filters, e => e.DateOfJoining)
		};
	}
}
