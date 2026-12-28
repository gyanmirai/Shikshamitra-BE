using System;
using System.Collections.Generic;
using System.Linq;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;

namespace ShikshaMitra.HR.Policies;

public static class WorkCalendarPolicyChangeDetector
{
	public static bool IsUnchanged(
		WorkCalendarPolicy entity,
		CreateUpdateWorkCalendarPolicyDto input,
		IReadOnlyList<WorkCalendarHolidayDto> existingHolidays,
		HrPolicyStatus status,
		AttendanceWeeklyOffPattern weeklyOffPattern,
		WorkCalendarHolidaySyncMode holidaySyncMode)
	{
		return entity.AcademicYearId == input.AcademicYearId &&
			string.Equals(entity.Name, input.Name.Trim(), StringComparison.Ordinal) &&
			entity.Status == status &&
			NullableDatesEqual(entity.EffectiveFrom, input.EffectiveFrom) &&
			NullableDatesEqual(entity.EffectiveTo, input.EffectiveTo) &&
			entity.WeeklyOffPattern == weeklyOffPattern &&
			IntListsEqual(entity.GetCustomWeeklyOffs(), NormalizeWeeklyOffs(input.CustomWeeklyOffs)) &&
			entity.HolidaySyncMode == holidaySyncMode &&
			HolidaysEqual(existingHolidays, input.Holidays);
	}

	public static DateOnly ResolveHolidayFromDate(WorkCalendarHolidayDto row) =>
		row.FromDate ?? row.Date;

	public static DateOnly ResolveHolidayToDate(WorkCalendarHolidayDto row) =>
		row.ToDate ?? row.FromDate ?? row.Date;

	private static IReadOnlyList<int> NormalizeWeeklyOffs(IReadOnlyList<int>? values) =>
		values?.Distinct().OrderBy(x => x).ToList() ?? [];

	private static bool NullableDatesEqual(DateTime? left, DateTime? right) =>
		left?.Date == right?.Date;

	private static bool IntListsEqual(IReadOnlyList<int> left, IReadOnlyList<int> right) =>
		left.Count == right.Count && left.Zip(right).All(pair => pair.First == pair.Second);

	private static bool HolidaysEqual(
		IReadOnlyList<WorkCalendarHolidayDto> left,
		IReadOnlyList<WorkCalendarHolidayDto>? right)
	{
		var leftRows = NormalizeHolidayRows(left);
		var rightRows = NormalizeHolidayRows(right ?? []);
		return leftRows.Count == rightRows.Count && leftRows.Zip(rightRows).All(pair =>
			pair.First.AcademicYearId == pair.Second.AcademicYearId &&
			pair.First.FromDate == pair.Second.FromDate &&
			pair.First.ToDate == pair.Second.ToDate &&
			string.Equals(pair.First.HolidayName, pair.Second.HolidayName, StringComparison.Ordinal) &&
			string.Equals(pair.First.Source, pair.Second.Source, StringComparison.Ordinal) &&
			pair.First.CalendarHolidayId == pair.Second.CalendarHolidayId &&
			pair.First.IsIncluded == pair.Second.IsIncluded &&
			string.Equals(pair.First.Notes, pair.Second.Notes, StringComparison.Ordinal));
	}

	// Match by persisted content. Manual IDs are used by payroll overrides and
	// caller-supplied row IDs cannot establish ownership.
	internal static (List<WorkCalendarHolidayDto> Removed, List<WorkCalendarHolidayDto> Added) Changes(
		IReadOnlyList<WorkCalendarHolidayDto> before, IReadOnlyList<WorkCalendarHolidayDto> after, Guid year)
	{
		var existing = before.GroupBy(x => Normalize(x, year))
			.ToDictionary(x => x.Key, x => new Queue<WorkCalendarHolidayDto>(x));
		var added = new List<WorkCalendarHolidayDto>();
		foreach (var row in after)
			if (!existing.TryGetValue(Normalize(row, year), out var matches) || !matches.TryDequeue(out _))
				added.Add(row);
		return (existing.Values.SelectMany(x => x).ToList(), added);
	}

	private static NormalizedHolidayRow Normalize(WorkCalendarHolidayDto row, Guid year) => new(
		year, ResolveHolidayFromDate(row), ResolveHolidayToDate(row), row.HolidayName?.Trim() ?? string.Empty,
		HrPolicyMapping.MapWorkCalendarHolidaySource(HrPolicyMapping.ParseWorkCalendarHolidaySource(row.Source)),
		row.CalendarHolidayId, row.IsIncluded, row.Notes?.Trim() ?? string.Empty);

	private static List<NormalizedHolidayRow> NormalizeHolidayRows(IReadOnlyList<WorkCalendarHolidayDto> rows) =>
		rows.Select(row => Normalize(row, row.AcademicYearId))
			.OrderBy(row => row.FromDate)
			.ThenBy(row => row.ToDate)
			.ThenBy(row => row.HolidayName)
			.ThenBy(row => row.Source)
			.ThenBy(row => row.CalendarHolidayId)
			.ToList();

	private sealed record NormalizedHolidayRow(
		Guid AcademicYearId,
		DateOnly FromDate,
		DateOnly ToDate,
		string HolidayName,
		string Source,
		Guid? CalendarHolidayId,
		bool IsIncluded,
		string Notes);
}
