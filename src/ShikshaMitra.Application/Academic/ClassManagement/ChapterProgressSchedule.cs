using System;

namespace ShikshaMitra.Academic.ClassManagement.ChapterProgress;

internal static class ChapterProgressSchedule
{
	internal static int CalculateExpectedProgress(DateTime? plannedStartDate, DateTime? plannedEndDate)
	{
		if (!plannedStartDate.HasValue || !plannedEndDate.HasValue)
		{
			return 0;
		}

		var start = plannedStartDate.Value.Date;
		var end = plannedEndDate.Value.Date;
		var today = DateTime.UtcNow.Date;

		if (end < start)
		{
			return 0;
		}

		if (today < start)
		{
			return 0;
		}

		if (today >= end)
		{
			return 100;
		}

		var totalWorkingDays = CountWorkingDays(start, end);
		var elapsedWorkingDays = CountWorkingDays(start, today);

		if (totalWorkingDays <= 0)
		{
			return 0;
		}

		return Math.Clamp((int) Math.Round(elapsedWorkingDays * 100d / totalWorkingDays), 0, 100);
	}

	internal static int CountWorkingDays(DateTime startDate, DateTime endDate)
	{
		var days = (endDate.Date - startDate.Date).Days + 1;
		if (days <= 0) return 0;

		var weekdays = days / 7 * 5;
		for (var offset = 0; offset < days % 7; offset++)
		{
			var day = (DayOfWeek)(((int)startDate.DayOfWeek + offset) % 7);
			if (day is not DayOfWeek.Saturday and not DayOfWeek.Sunday) weekdays++;
		}
		return weekdays;
	}

	internal static string CalculateChapterStatus(int progress, DateTime? plannedStartDate, DateTime? plannedEndDate)
	{
		var today = DateTime.UtcNow.Date;

		if (progress >= 100)
		{
			return "Completed";
		}

		if (plannedEndDate.HasValue && plannedEndDate.Value.Date < today)
		{
			return "Delayed";
		}

		if (progress > 0)
		{
			return "In Progress";
		}

		if (plannedStartDate.HasValue && plannedStartDate.Value.Date <= today)
		{
			return "Due To Start";
		}

		return "Not Started";
	}

	internal static string CalculateScheduleStatus(int progress, int expectedProgress, bool isCompleted)
	{
		if (isCompleted)
		{
			return "Completed";
		}

		var variance = progress - expectedProgress;
		return variance switch
		{
			>= 0 => "On Track",
			>= -10 => "Slightly Behind",
			>= -25 => "Delayed",
			_ => "Critically Delayed"
		};
	}

	internal static string CalculateRiskLevel(int progress, int expectedProgress, DateTime? lastUpdatedAt)
	{
		if (progress >= 100)
		{
			return "Low";
		}

		var variance = progress - expectedProgress;
		if (variance <= -30)
		{
			return "Critical";
		}

		if (variance <= -15)
		{
			return "High";
		}

		if (variance < 0)
		{
			return "Medium";
		}

		if (lastUpdatedAt.HasValue && lastUpdatedAt.Value.Date <= DateTime.UtcNow.Date.AddDays(-14))
		{
			return "Medium";
		}

		return "Low";
	}

	internal static int GetRiskRank(string riskLevel)
	{
		return riskLevel switch
		{
			"Critical" => 4,
			"High" => 3,
			"Medium" => 2,
			"Low" => 1,
			_ => 0
		};
	}

	internal static string GetRiskLevelFromRank(int rank)
	{
		return rank switch
		{
			>= 4 => "Critical",
			3 => "High",
			2 => "Medium",
			1 => "Low",
			_ => "Low"
		};
	}
}
