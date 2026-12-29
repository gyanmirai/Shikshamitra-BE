using System;
using System.Collections.Generic;
using System.Linq;
using ShikshaMitra.Students.Attendance;

namespace ShikshaMitra.Students.Dashboard;

internal readonly record struct DashboardAttendanceRegisterKey(Guid StandardId, Guid DivisionId, DateOnly Date);

/// <summary>Aggregates the canonical dated facts; never averages percentages or treats unknown credits as absences.</summary>
internal sealed class StudentAdminAttendanceAnalyticsAccumulator(bool includeDivisions = false, bool includeSeries = true)
{
	private readonly HashSet<DashboardAttendanceRegisterKey> expectedRegisters = [];
	private readonly HashSet<DashboardAttendanceRegisterKey> unresolvedRegisters = [];
	private readonly Dictionary<DateOnly, Credits> dayCredits = [];
	private readonly Dictionary<Guid, Credits> classCredits = [];
	private readonly Dictionary<Guid, Credits> divisionCredits = [];

	internal void AddBatch(IReadOnlyList<AttendanceDatedStrengthFact> facts)
	{
		foreach (var fact in facts)
		{
			var register = new DashboardAttendanceRegisterKey(fact.StandardId, fact.DivisionId, DateOnly.FromDateTime(fact.Date));
			if (fact.RegisterExpected) expectedRegisters.Add(register);
			else unresolvedRegisters.Add(register);
		}

		// A student enrollment may have more than one recorded historical placement on a school day.
		// These are the same duplicate/conflict rules used by the owning attendance register report.
		if (includeSeries)
			foreach (var group in facts.GroupBy(fact => (fact.EnrollmentId, Day: DateOnly.FromDateTime(fact.Date))))
				dayCredits[group.Key.Day] = dayCredits.GetValueOrDefault(group.Key.Day) + CreditsFor(group);
		if (includeDivisions)
			foreach (var group in facts.GroupBy(fact => (fact.DivisionId, fact.EnrollmentId, fact.Date)))
				divisionCredits[group.Key.DivisionId] = divisionCredits.GetValueOrDefault(group.Key.DivisionId) + CreditsFor(group);
		else
			foreach (var group in facts.GroupBy(fact => (fact.StandardId, fact.EnrollmentId, fact.Date)))
				classCredits[group.Key.StandardId] = classCredits.GetValueOrDefault(group.Key.StandardId) + CreditsFor(group);
	}

	internal List<StudentAdminDashboardAttendancePointDto> Points(DateOnly from, DateOnly to, string groupBy,
		IReadOnlySet<DashboardAttendanceRegisterKey> submittedRegisters)
	{
		var registersByDay = expectedRegisters.GroupBy(register => register.Date)
			.ToDictionary(group => group.Key, group => (Expected: group.Count(), Submitted: group.Count(submittedRegisters.Contains)));
		var unresolvedDays = unresolvedRegisters.Select(register => register.Date).ToHashSet();
		var points = new List<StudentAdminDashboardAttendancePointDto>();
		for (var start = from; start <= to;)
		{
			var end = BucketEnd(start, groupBy);
			if (end > to) end = to;
			var credits = new Credits();
			var expected = 0;
			var submitted = 0;
			var unresolved = false;
			for (var dayNumber = start.DayNumber; dayNumber <= end.DayNumber; dayNumber++)
			{
				var date = DateOnly.FromDayNumber(dayNumber);
				credits += dayCredits.GetValueOrDefault(date);
				var counts = registersByDay.GetValueOrDefault(date);
				expected += counts.Expected;
				submitted += counts.Submitted;
				unresolved |= unresolvedDays.Contains(date);
			}
			points.Add(new(start, end, expected, submitted, unresolved ? null : Percentage(submitted, expected),
				unresolved ? null : credits.Rate, !unresolved && !credits.Incomplete && expected > 0 && submitted == expected));
			start = end.AddDays(1);
		}
		return points;
	}

	internal List<StudentAdminDashboardAttendanceClassDto> Classes(IReadOnlySet<DashboardAttendanceRegisterKey> submittedRegisters,
		IReadOnlyDictionary<Guid, string> labels, Func<Guid, string> link)
	{
		var byClass = expectedRegisters.ToLookup(register => register.StandardId);
		var unresolved = unresolvedRegisters.Select(register => register.StandardId).ToHashSet();
		return byClass.Select(group => group.Key).Union(unresolved).Select(id =>
		{
			var expected = byClass[id].Count();
			var submitted = byClass[id].Count(submittedRegisters.Contains);
			return new StudentAdminDashboardAttendanceClassDto(id, labels[id], expected, submitted,
				unresolved.Contains(id) ? null : Percentage(submitted, expected), unresolved.Contains(id) ? null : classCredits.GetValueOrDefault(id).Rate, link(id));
		})
			.OrderBy(item => item.ClassName, StringComparer.OrdinalIgnoreCase).ThenBy(item => item.StandardId).ToList();
	}

	internal List<StudentAdminDashboardAttendanceClassDto> Divisions(IReadOnlySet<DashboardAttendanceRegisterKey> submittedRegisters,
		IReadOnlyDictionary<Guid, string> classes, IReadOnlyDictionary<Guid, string> divisions, Func<Guid, Guid, string> link)
	{
		var byDivision = expectedRegisters.ToLookup(register => (register.StandardId, register.DivisionId));
		var unresolved = unresolvedRegisters.Select(register => (register.StandardId, register.DivisionId)).ToHashSet();
		return byDivision.Select(group => group.Key).Union(unresolved).Select(key =>
		{
			var expected = byDivision[key].Count();
			var submitted = byDivision[key].Count(submittedRegisters.Contains);
			return new StudentAdminDashboardAttendanceClassDto(key.StandardId, classes[key.StandardId], expected, submitted,
				unresolved.Contains(key) ? null : Percentage(submitted, expected),
				unresolved.Contains(key) ? null : divisionCredits.GetValueOrDefault(key.DivisionId).Rate, link(key.StandardId, key.DivisionId))
			{ DivisionId = key.DivisionId, DivisionName = divisions[key.DivisionId] };
		}).OrderBy(item => item.ClassName, StringComparer.OrdinalIgnoreCase).ThenBy(item => item.DivisionName, StringComparer.OrdinalIgnoreCase)
			.ThenBy(item => item.DivisionId).ToList();
	}

	private static DateOnly BucketEnd(DateOnly start, string groupBy) => groupBy switch
	{
		"day" => start,
		"month" => new DateOnly(start.Year, start.Month, DateTime.DaysInMonth(start.Year, start.Month)),
		_ => start.AddDays((7 + (int)DayOfWeek.Sunday - (int)start.DayOfWeek) % 7)
	};

	private static Credits CreditsFor(IEnumerable<AttendanceDatedStrengthFact> facts)
	{
		var recorded = facts.Where(fact => fact.RecordedForPercentage).ToList();
		if (recorded.Count > 1) return new(0, 0, true);
		var selected = recorded.SingleOrDefault() ?? facts.FirstOrDefault(fact => fact.ExpectedForPercentage);
		if (selected == null) return default;
		return selected.RecordedForPercentage && !selected.ProvisionalForPercentage
			? new(selected.PresentCredit, selected.DenominatorCredit, false)
			: new(0, 0, true);
	}

	private static double? Percentage(double numerator, double denominator) => denominator > 0
		? Math.Round(numerator * 100d / denominator, 2) : null;

	private readonly record struct Credits(double Present, double Denominator, bool Incomplete)
	{
		public double? Rate => Incomplete ? null : Percentage(Present, Denominator);
		public static Credits operator +(Credits left, Credits right) => new(left.Present + right.Present,
			left.Denominator + right.Denominator, left.Incomplete || right.Incomplete);
	}
}
