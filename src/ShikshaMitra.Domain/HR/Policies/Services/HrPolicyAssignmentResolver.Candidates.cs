using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.HR.Employees;

namespace ShikshaMitra.HR.Policies;

public partial class HrPolicyAssignmentResolver
{
	internal async Task<bool> HasNoBatchAssignmentsAsync(Guid year, DateTime from, DateTime through)
	{
		if (batchAssignmentsByTarget == null || batchPeriod is not { } period || from < period.Start || through > period.End || through < from)
			return false;
		return (await ReadBatchCandidatesAsync(year, period, default)).Count == 0;
	}

	private async Task<List<HrPolicyAssignment>> ReadCandidatesAsync(
		Guid year, DateTime date, List<string> targetKeys, CancellationToken cancellationToken)
	{
		if (pageAssignments != null)
		{
			return await ReadPageCandidatesAsync(pageAssignments, year, date, targetKeys, cancellationToken);
		}

		if (batchPeriod is { } period && batchAssignmentsByTarget != null)
		{
			var byTarget = await ReadBatchCandidatesAsync(year, period, cancellationToken);
			return targetKeys.SelectMany(key => byTarget[key])
				.Where(x => x.EffectiveFrom <= date && (!x.EffectiveTo.HasValue || x.EffectiveTo.Value >= date))
				.ToList();
		}

		if (batchAssignments?.TryGetValue((year, date), out var datedAssignments) == true)
		{
			return datedAssignments.Where(x => targetKeys.Contains(x.TargetKey)).ToList();
		}

		var datedQuery = await GetDatedQueryAsync(year, date);
		if (batchAssignments == null)
		{
			return await AsyncExecuter.ToListAsync(datedQuery.Where(x => targetKeys.Contains(x.TargetKey)), cancellationToken);
		}

		var all = await AsyncExecuter.ToListAsync(datedQuery, cancellationToken);
		batchAssignments[(year, date)] = all;
		return all.Where(x => targetKeys.Contains(x.TargetKey)).ToList();
	}

	private async Task<ILookup<string, HrPolicyAssignment>> ReadBatchCandidatesAsync(
		Guid year, (DateTime Start, DateTime End) period, CancellationToken cancellationToken)
	{
		if (!batchAssignmentsByTarget!.TryGetValue(year, out var byTarget))
		{
			var query = await assignmentRepository.GetQueryableAsync();
			var assignments = await AsyncExecuter.ToListAsync(query.Where(x =>
				x.AcademicYearId == year && x.IsActive && x.EffectiveFrom <= period.End &&
				(!x.EffectiveTo.HasValue || x.EffectiveTo.Value >= period.Start)), cancellationToken);
			batchAssignmentsByTarget[year] = byTarget = assignments.ToLookup(x => x.TargetKey);
		}
		return byTarget;
	}

	private async Task<IQueryable<HrPolicyAssignment>> GetDatedQueryAsync(Guid year, DateTime date) =>
		(await GetEffectiveQueryAsync(date)).Where(x => x.AcademicYearId == year);

	private async Task<IQueryable<HrPolicyAssignment>> GetEffectiveQueryAsync(DateTime date) =>
		(await assignmentRepository.GetQueryableAsync()).Where(x =>
			x.IsActive && x.EffectiveFrom <= date &&
			(!x.EffectiveTo.HasValue || x.EffectiveTo.Value >= date));

	private async Task<Ranked> GetRankedCandidatesAsync(IEmployeeGroupCandidate employee, Guid academicYearId,
		(DateTime Start, DateTime End) period, CancellationToken cancellationToken)
	{
		var key = (academicYearId, employee.Id);
		if (!batchRankedAssignments!.TryGetValue(key, out var ranked))
		{
			var byTarget = await ReadBatchCandidatesAsync(academicYearId, period, cancellationToken);
			// No effective assignments means no current or historic membership can change the result.
			if (byTarget.Count == 0)
				return batchRankedAssignments[key] = new Ranked([], new DatedPolicyMembership([], []));
			var batchTargetKeys = await GetTargetKeysAsync(employee, null, academicYearId, cancellationToken);
			var rows = batchTargetKeys.All.OrderByDescending(target => target.Specificity)
				.GroupBy(target => target.Specificity)
				.SelectMany(tier => tier.SelectMany(target => byTarget[target.TargetKey].Where(candidate => candidate.TargetType == target.TargetType))
					.OrderByDescending(candidate => candidate.Priority).ThenByDescending(candidate => candidate.EffectiveFrom)
					.ThenBy(candidate => candidate.Id)).ToArray();
			ranked = new Ranked(rows, batchTargetKeys.Membership!);
			batchRankedAssignments.Add(key, ranked);
		}
		return ranked;
	}

	internal async Task<IEnumerable<DateTime>> MembershipDatesAsync(Employee employee, Guid year) =>
		(await GetTargetKeysAsync(employee, null, year, default)).Membership!.ChangeDates;

	private async Task<TargetSet> GetTargetKeysAsync(
		IEmployeeGroupCandidate? employee, Guid? groupId, Guid year, CancellationToken cancellationToken)
	{
		if (batchTargets == null || employee == null)
			return await BuildTargetKeysAsync(employee, groupId, year, cancellationToken);

		var key = (year, employee.Id);
		if (!batchTargets.TryGetValue(key, out var targets))
			batchTargets[key] = targets = await BuildTargetKeysAsync(employee, groupId, year, cancellationToken);
		return targets;
	}

	private async Task<TargetSet> BuildTargetKeysAsync(
		IEmployeeGroupCandidate? employee,
		Guid? groupId,
		Guid academicYearId,
		CancellationToken cancellationToken)
	{
		var targets = new List<PolicyTargetKey>();
		DatedPolicyMembership? membership = null;
		if (employee != null)
		{
			targets.Add(new PolicyTargetKey(HrPolicyAssignmentTargetType.Employee, employee.Id.ToString("D").ToLowerInvariant(), 100));
			if (batchGroups == null || !batchGroups.TryGetValue(academicYearId, out var data))
			{
				var groups = await groupRepository.GetListWithDetailsAsync(academicYearId, cancellationToken: cancellationToken);
				Guid[]? ids = batchGroups == null ? [employee.Id] : pageAssignments?.Ids.ToArray();
				var changes = await groupRepository.ReadPolicyChangesAsync(academicYearId,
					DateOnly.FromDateTime(batchPeriod?.Start ?? DateTime.MinValue), ids, cancellationToken: cancellationToken);
				data = new GroupData(groups.ToDictionary(g => g.Id.ToString("D"), HrPolicyGroupMembership.BuildMatcher), (changes ?? []).ToLookup(x => x.EmployeeId));
				batchGroups?.Add(academicYearId, data);
			}
			var current = data.Groups.Where(group => group.Value(employee))
				.Select(group => group.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
			membership = new DatedPolicyMembership(current, data.Changes[employee.Id]);
			targets.AddRange(membership.AllKeys.Distinct().Select(key => new PolicyTargetKey(HrPolicyAssignmentTargetType.Group, key, 50)));
		}
		else if (groupId.HasValue)
		{
			targets.Add(new PolicyTargetKey(HrPolicyAssignmentTargetType.Group, groupId.Value.ToString("D").ToLowerInvariant(), 50));
		}

		return new(targets, membership);
	}

	private sealed record PolicyTargetKey(HrPolicyAssignmentTargetType TargetType, string TargetKey, int Specificity);
}
