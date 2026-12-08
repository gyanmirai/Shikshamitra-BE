using System;
using System.Collections.Generic;

namespace ShikshaMitra.Students.Attendance;

/// <summary>Aggregates slide-window credits without retaining student report rows across batches.</summary>
internal sealed class AttendanceReportTrend
{
	private readonly Dictionary<DateOnly, DailyCredits> days = [];

	public int BelowTargetCount { get; private set; }

	public void Add(IEnumerable<AttendanceSummaryDto> rows)
	{
		foreach (var row in rows)
		{
			if (AttendanceRegisterQueryService.QualifiesBelowTarget(row)) BelowTargetCount++;
			foreach (var day in row.Daily)
			{
				if (!day.Expected) continue;
				var date = DateOnly.FromDateTime(day.Date);
				var credits = days.GetValueOrDefault(date);
				days[date] = day.Recorded && !day.IsProvisional
					? credits with { Present = credits.Present + day.PresentCredit, Denominator = credits.Denominator + day.DenominatorCredit }
					: credits with { Incomplete = true };
			}
		}
	}

	public List<AttendanceReportTrendPoint> Points(DateOnly from, DateOnly to)
	{
		var points = new List<AttendanceReportTrendPoint>();
		for (var dayNumber = from.DayNumber; dayNumber <= to.DayNumber; dayNumber++)
		{
			var date = DateOnly.FromDayNumber(dayNumber);
			var credits = days.GetValueOrDefault(date);
			points.Add(new(date, !credits.Incomplete && credits.Denominator > 0
				? Math.Round(credits.Present * 100d / credits.Denominator, 2) : null));
		}
		return points;
	}

	private readonly record struct DailyCredits(double Present, double Denominator, bool Incomplete);
}

internal sealed record AttendanceReportTrendPoint(DateOnly Date, double? Percentage);
