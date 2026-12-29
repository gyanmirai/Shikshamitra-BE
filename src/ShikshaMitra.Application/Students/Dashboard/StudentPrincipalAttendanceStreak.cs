using System;
using System.Collections.Generic;
using System.Linq;
using ShikshaMitra.Students.Attendance;

namespace ShikshaMitra.Students.Dashboard;

internal sealed record StudentPrincipalAbsenceStreak(Guid StudentId, Guid EnrollmentId, Guid StandardId, Guid DivisionId,
	IReadOnlyList<DateOnly> Dates);

/// <summary>Each enrollment contributes only its current uninterrupted, verified absence run.</summary>
internal static class StudentPrincipalAttendanceStreak
{
	internal const int MinimumDays = 3;

	internal static List<StudentPrincipalAbsenceStreak> Read(IReadOnlyList<AttendanceDatedStrengthFact> facts, DateOnly asOf,
		Func<Guid, DateOnly, bool> isKnownNonWorking)
	{
		var results = new List<StudentPrincipalAbsenceStreak>();
		foreach (var enrollment in facts.GroupBy(fact => fact.EnrollmentId))
		{
			var dates = new List<DateOnly>();
			var cursor = asOf;
			AttendanceDatedStrengthFact? latest = null;
			foreach (var group in enrollment.GroupBy(fact => DateOnly.FromDateTime(fact.Date)).OrderByDescending(group => group.Key))
			{
				if (group.Key > asOf) continue;
				// Multiple dated marks represent a conflict. Drafts, unresolved calendars and leave break the streak.
				var fact = group.Count() == 1 ? group.First() : null;
				if (fact == null || !fact.RegisterExpected || !fact.Submitted || !fact.RecordedForPercentage ||
					fact.ProvisionalForPercentage || fact.MarkConflict || fact.ApprovedLeave || fact.Status != AttendanceStatus.Absent)
					break;
				var gap = false;
				for (var day = cursor; day > group.Key; day = day.AddDays(-1))
				{
					if (!isKnownNonWorking(fact.DivisionId, day) || latest != null && !isKnownNonWorking(latest.DivisionId, day))
					{
						gap = true;
						break;
					}
				}
				if (gap) break;
				latest ??= fact;
				dates.Add(group.Key);
				cursor = group.Key.AddDays(-1);
			}
			if (latest != null && dates.Count >= MinimumDays)
				results.Add(new(latest.StudentId, latest.EnrollmentId, latest.StandardId, latest.DivisionId, dates));
		}
		return results;
	}
}
