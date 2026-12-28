using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using ShikshaMitra.HR.Employees.Onboarding;
using MinuteRange = ShikshaMitra.HR.Employees.Onboarding.EmployeeApplicationTableInput.MinuteRange;

namespace ShikshaMitra.HR.Reports;

public sealed partial class HrReportingTableQuery
{
	internal EmployeeApplicationTableInput? OnboardingPage()
	{
		// Never partially page a mixed request. Contact, assignment and status ordering
		// need the original display comparison, as do repeated (OR) timestamp filters.
		if (!string.IsNullOrWhiteSpace(_query.Search) ||
			_query.Sorts.Any(sort => sort.Column is not ("submittedAt" or "tokenExpiresAt")) ||
			_query.Filters.Any(filter => filter.Column is not ("submittedAt" or "tokenExpiresAt" or "status")) ||
			!TryMinuteRange("submittedAt", out var submitted) || !TryMinuteRange("tokenExpiresAt", out var expiry))
			return null;

		var statusFilters = _query.Filters.Where(filter => filter.Column == "status").Select(Compile).ToArray();
		EmployeeApplicationStatus[]? statuses = null;
		if (statusFilters.Length > 0)
		{
			// Evaluate the existing label and numeric comparisons over the enum once.
			statuses = Enum.GetValues<EmployeeApplicationStatus>().Where(status =>
			{
				var row = new Dictionary<string, object?>
				{
					["status"] = new HrOperationalEnumValue(status.ToString(), JsonSerializer.SerializeToElement(status))
				};
				return statusFilters.Any(matches => matches(row));
			}).ToArray();
		}
		return new EmployeeApplicationTableInput
		{
			Statuses = statuses,
			Submitted = submitted,
			Expiry = expiry,
			Sorts = _query.Sorts.Select(sort => new EmployeeApplicationTableInput.TimestampSort(
				sort.Column == "submittedAt", sort.Direction == "desc")).ToArray()
		};
	}

	private bool TryMinuteRange(string column, out MinuteRange range)
	{
		range = default;
		var filters = _query.Filters.Where(filter => filter.Column == column).ToArray();
		if (filters.Length == 0) return true;
		if (filters.Length != 1) return false;
		var filter = filters[0];
		var value = (DateTime)Parse(filter.Value, "datetime");
		var local = new DateTime(value.Year, value.Month, value.Day, value.Hour, value.Minute, 0);
		if (local.Year is 1 or 9999 || _timezone.IsInvalidTime(local) || _timezone.IsAmbiguousTime(local))
			return false;

		// Both endpoints are inclusive at the precision of the school-local display.
		var start = TimeZoneInfo.ConvertTimeToUtc(local, _timezone);
		range = new(filter.Type == "before" ? null : start, filter.Type == "after" ? null : start.AddMinutes(1));
		return true;
	}
}
