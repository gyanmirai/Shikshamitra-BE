using System;
using System.Collections.Generic;
using System.Linq;

namespace ShikshaMitra.HR.Policies;

// This timeline affects policy choice only. Current authorization always uses live scope.
public sealed class DatedPolicyMembership
{
	private readonly HashSet<string> current;
	private readonly Dictionary<DateOnly, HashSet<string>> before = [];
	private readonly DateOnly[] dates;

	public DatedPolicyMembership(HashSet<string> current, IEnumerable<HrPolicyGroupChange> changes)
	{
		this.current = current;
		var later = current;
		foreach (var day in changes.GroupBy(x => x.EffectiveFrom).OrderByDescending(x => x.Key))
		{
			var earlier = new HashSet<string>(later, StringComparer.OrdinalIgnoreCase);
			foreach (var row in day)
			{
				var key = row.GroupId.ToString("D");
				if (row.WasMember) earlier.Add(key);
				else earlier.Remove(key);
			}
			before.Add(day.Key, earlier);
			later = earlier;
		}
		dates = before.Keys.Order().ToArray();
	}

	public IEnumerable<DateTime> ChangeDates => dates.Select(x => x.ToDateTime(TimeOnly.MinValue));
	public IEnumerable<string> AllKeys => before.Values.SelectMany(x => x).Concat(current);

	public bool Includes(string key, DateTime from, DateTime? to)
	{
		var start = DateOnly.FromDateTime(from);
		var end = to.HasValue ? DateOnly.FromDateTime(to.Value) : DateOnly.MaxValue;
		return On(start).Contains(key) || dates.Any(d => d > start && d <= end && On(d).Contains(key));
	}

	public HashSet<string> On(DateOnly date)
	{
		if (dates.Length == 0 || date >= dates[^1]) return current;
		var index = Array.BinarySearch(dates, date);
		return before[dates[index < 0 ? ~index : index + 1]];
	}
}
