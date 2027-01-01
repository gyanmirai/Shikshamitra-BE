using System;
using System.Collections.Generic;
using Volo.Abp.Validation;

namespace ShikshaMitra.Application.Communication;

public partial class CommunicationAppService
{
	private static (DateOnly From, DateOnly To) ResolveDashboardActivityRange(DateOnly today, DateOnly? fromDate, DateOnly? toDate)
	{
		if (!fromDate.HasValue && !toDate.HasValue)
			return (today.AddDays(-6), today);
		if (fromDate is not { } from || toDate is not { } to || from == DateOnly.MinValue || to == DateOnly.MaxValue ||
			from > to || to.DayNumber - from.DayNumber >= 93)
			throw new AbpValidationException("Choose a valid activity date range of up to 93 calendar days.");
		return (from, to);
	}

	// Use the same seven-day SQL grouping shape for every window. The final short window repeats its
	// exclusive end boundary, so no row can enter a padded bucket.
	private static IEnumerable<(int Offset, T Start, T Day1, T Day2, T Day3, T Day4, T Day5, T Day6, T End)>
		DashboardActivityWindows<T>(IReadOnlyList<T> boundaries)
	{
		for (var offset = 0; offset < boundaries.Count - 1; offset += 7)
		{
			var end = Math.Min(offset + 7, boundaries.Count - 1);
			yield return (offset, boundaries[offset], boundaries[Math.Min(offset + 1, end)],
				boundaries[Math.Min(offset + 2, end)], boundaries[Math.Min(offset + 3, end)],
				boundaries[Math.Min(offset + 4, end)], boundaries[Math.Min(offset + 5, end)],
				boundaries[Math.Min(offset + 6, end)], boundaries[end]);
		}
	}
}
