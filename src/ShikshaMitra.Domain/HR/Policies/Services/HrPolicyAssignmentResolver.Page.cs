using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.HR.Employees;

namespace ShikshaMitra.HR.Policies;

public partial class HrPolicyAssignmentResolver
{
	private sealed class PageAssignments(Employee[] employees)
	{
		public Employee[] Employees { get; } = employees;
		public HashSet<Guid> Ids { get; } = employees.Select(e => e.Id).ToHashSet();
		public Dictionary<(Guid, DateTime), bool> HasCandidates { get; } = new();
		public Dictionary<Guid, HashSet<string>> KeysByYear { get; } = new();
		public Dictionary<(Guid, DateTime), ILookup<string, HrPolicyAssignment>> ByDate { get; } = new();
	}

	private async Task<bool> HasPageCandidatesAsync(PageAssignments page, Guid year, DateTime date,
		CancellationToken cancellationToken)
	{
		if (!page.HasCandidates.TryGetValue((year, date), out var any))
		{
			var keys = page.Ids.Select(id => id.ToString("D")).ToArray();
			var query = await GetDatedQueryAsync(year, date);
			any = await AsyncExecuter.AnyAsync(query.Where(x => x.TargetType == HrPolicyAssignmentTargetType.Group ||
				Enumerable.Contains(keys, x.TargetKey)), cancellationToken);
			page.HasCandidates.Add((year, date), any);
		}
		return any;
	}

	private async Task<List<HrPolicyAssignment>> ReadPageCandidatesAsync(
		PageAssignments page, Guid year, DateTime date, List<string> targetKeys, CancellationToken cancellationToken)
	{
		if (!page.KeysByYear.TryGetValue(year, out var keys))
		{
			keys = new HashSet<string>();
			foreach (var employee in page.Employees)
			{
				var targets = await GetTargetKeysAsync(employee, null, year, cancellationToken);
				keys.UnionWith(targets.All.Select(target => target.TargetKey));
			}

			page.KeysByYear.Add(year, keys);
		}

		if (!keys.IsSupersetOf(targetKeys))
		{
			var scopedQuery = await GetDatedQueryAsync(year, date);
			return await AsyncExecuter.ToListAsync(scopedQuery.Where(x => targetKeys.Contains(x.TargetKey)), cancellationToken);
		}

		if (!page.ByDate.TryGetValue((year, date), out var byTarget))
		{
			var query = await GetDatedQueryAsync(year, date);
			var assignments = await AsyncExecuter.ToListAsync(query.Where(x => keys.Contains(x.TargetKey)), cancellationToken);
			byTarget = assignments.ToLookup(assignment => assignment.TargetKey);
			page.ByDate.Add((year, date), byTarget);
		}

		return targetKeys.SelectMany(key => byTarget[key]).ToList();
	}
}
