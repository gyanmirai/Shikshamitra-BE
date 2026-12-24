using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.HR.Employees;

namespace ShikshaMitra.HR.Policies;

public partial class HrPolicyAssignmentResolver
{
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
		(await assignmentRepository.GetQueryableAsync()).Where(x =>
			x.AcademicYearId == year && x.IsActive && x.EffectiveFrom <= date &&
			(!x.EffectiveTo.HasValue || x.EffectiveTo.Value >= date));

	private async Task<Ranked> GetRankedCandidatesAsync(IEmployeeGroupCandidate employee, Guid academicYearId,
		(DateTime Start, DateTime End) period, CancellationToken cancellationToken)
	{
		var key = (academicYearId, employee.Id);
		if (!batchRankedAssignments!.TryGetValue(key, out var ranked))
		{
			var batchTargetKeys = await GetTargetKeysAsync(employee, null, academicYearId, cancellationToken);
			var byTarget = await ReadBatchCandidatesAsync(academicYearId, period, cancellationToken);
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
}
