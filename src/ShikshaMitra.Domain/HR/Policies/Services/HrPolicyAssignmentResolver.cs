using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Groups;
using ShikshaMitra.HR.Employees;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Domain.Services;

namespace ShikshaMitra.HR.Policies;

public partial class HrPolicyAssignmentResolver(
	IRepository<HrPolicyAssignment, Guid> assignmentRepository,
	IGroupRepository groupRepository)
	: DomainService
{
	private Dictionary<Guid, List<Group>>? batchGroups;
	private Dictionary<(Guid, DateTime), List<HrPolicyAssignment>>? batchAssignments;
	private Dictionary<Guid, ILookup<string, HrPolicyAssignment>>? batchAssignmentsByTarget;
	private Dictionary<(Guid Year, Guid Employee), List<PolicyTargetKey>>? batchTargets;
	private Dictionary<(Guid Year, Guid Employee), HrPolicyAssignment[]>? batchRankedAssignments;
	private (DateTime Start, DateTime End)? batchPeriod;
	private PageAssignments? pageAssignments;

	internal bool HasSameBatchAttendancePolicy(Guid employeeId, Guid yearId, DateTime previous, DateTime next)
	{
		if (batchPeriod is not { } period || previous < period.Start || next > period.End || previous > next ||
			batchRankedAssignments == null || !batchRankedAssignments.TryGetValue((yearId, employeeId), out var ranked))
			return false;

		return EffectiveAssignment(ranked, previous)?.AttendancePolicyId == EffectiveAssignment(ranked, next)?.AttendancePolicyId;
	}

	private static HrPolicyAssignment? EffectiveAssignment(HrPolicyAssignment[] candidates, DateTime date)
	{
		foreach (var candidate in candidates)
			if (candidate.IsEffectiveOn(date)) return candidate;
		return null;
	}

	internal IDisposable BeginReadBatch((DateTime Start, DateTime End)? period = null, Employee[]? pageEmployees = null)
	{
		var previousGroups = batchGroups;
		var previousAssignments = batchAssignments;
		var previousAssignmentsByTarget = batchAssignmentsByTarget;
		var previousTargets = batchTargets;
		var previousRankedAssignments = batchRankedAssignments;
		var previousPeriod = batchPeriod;
		var previousPage = pageAssignments;
		pageAssignments = pageEmployees == null ? null : new PageAssignments(pageEmployees);
		batchGroups = new();
		batchAssignments = period == null && pageEmployees == null ? new() : null;
		batchAssignmentsByTarget = period != null ? new() : null;
		batchTargets = period != null || pageEmployees != null ? new() : null;
		batchRankedAssignments = period != null && pageEmployees == null ? new() : null;
		batchPeriod = period;
		return new Volo.Abp.DisposeAction(() =>
		{
			batchGroups = previousGroups;
			batchAssignments = previousAssignments;
			batchAssignmentsByTarget = previousAssignmentsByTarget;
			batchTargets = previousTargets;
			batchRankedAssignments = previousRankedAssignments;
			batchPeriod = previousPeriod;
			pageAssignments = previousPage;
		});
	}

	internal async Task<HrPolicyAssignmentResolution> ResolveForEmployeeAsync(
		Employee employee,
		Guid academicYearId,
		DateTime date,
		CancellationToken cancellationToken,
		HrPolicyAssignment? proposedAssignment = null,
		Guid? replacedAssignmentId = null,
		bool includeSteps = true)
	{
		return await ResolveAsync(employee, null, academicYearId, date, cancellationToken, proposedAssignment, replacedAssignmentId, includeSteps);
	}

	internal async Task<HrPolicyAssignmentResolution> ResolvePreviewAsync(
		Guid? groupId,
		Guid academicYearId,
		DateTime date,
		CancellationToken cancellationToken,
		HrPolicyAssignment? proposedAssignment = null,
		Guid? replacedAssignmentId = null)
	{
		return await ResolveAsync(null, groupId, academicYearId, date, cancellationToken, proposedAssignment, replacedAssignmentId);
	}

	private async Task<HrPolicyAssignmentResolution> ResolveAsync(
		Employee? employee,
		Guid? groupId,
		Guid academicYearId,
		DateTime date,
		CancellationToken cancellationToken,
		HrPolicyAssignment? proposedAssignment,
		Guid? replacedAssignmentId,
		bool includeSteps = true)
	{
		if (employee is not null && !includeSteps && proposedAssignment is null && replacedAssignmentId is null &&
			batchPeriod is { } period && date >= period.Start && date <= period.End && batchRankedAssignments is not null)
		{
			var ranked = await GetRankedCandidatesAsync(employee, academicYearId, period, cancellationToken);
			return new HrPolicyAssignmentResolution(EffectiveAssignment(ranked, date), []);
		}

		var targets = await GetTargetKeysAsync(employee, groupId, academicYearId, cancellationToken);
		if (targets.Count == 0)
		{
			return new HrPolicyAssignmentResolution(null, [BuildDefaultStep("matched", "default_fallback")]);
		}

		var targetKeys = targets.Select(x => x.TargetKey).Distinct().ToList();
		var candidates = await ReadCandidatesAsync(academicYearId, date, targetKeys, cancellationToken);

		if (replacedAssignmentId.HasValue)
			candidates = candidates.Where(x => x.Id != replacedAssignmentId.Value).ToList();
		if (proposedAssignment != null)
		{
			var tenantId = CurrentTenant.Id;
			if (proposedAssignment.TenantId == tenantId &&
				proposedAssignment.AcademicYearId == academicYearId && proposedAssignment.IsEffectiveOn(date) &&
				targets.Any(target => target.TargetType == proposedAssignment.TargetType && target.TargetKey == proposedAssignment.TargetKey))
			{
				candidates.Add(proposedAssignment);
			}
		}

		var specificity = targets.ToDictionary(x => (x.TargetType, x.TargetKey), x => x.Specificity);
		var winner = candidates
			.Where(x => specificity.ContainsKey((x.TargetType, x.TargetKey)))
			.OrderByDescending(x => specificity[(x.TargetType, x.TargetKey)])
			.ThenByDescending(x => x.Priority)
			.ThenByDescending(x => x.EffectiveFrom)
			.ThenBy(x => x.Id)
			.FirstOrDefault();

		if (!includeSteps)
			return new HrPolicyAssignmentResolution(winner, []);

		var steps = BuildResolutionSteps(targets, candidates, winner);
		steps.Add(BuildDefaultStep(winner is null ? "matched" : "skipped", winner is null ? "default_fallback" : "lower_specificity"));
		return new HrPolicyAssignmentResolution(winner, steps);
	}

	private async Task<HrPolicyAssignment[]> GetRankedCandidatesAsync(IEmployeeGroupCandidate employee, Guid academicYearId,
		(DateTime Start, DateTime End) period, CancellationToken cancellationToken)
	{
		var key = (academicYearId, employee.Id);
		if (!batchRankedAssignments!.TryGetValue(key, out var ranked))
		{
			var batchTargetKeys = await GetTargetKeysAsync(employee, null, academicYearId, cancellationToken);
			var byTarget = await ReadBatchCandidatesAsync(academicYearId, period, cancellationToken);
			ranked = batchTargetKeys.OrderByDescending(target => target.Specificity)
				.GroupBy(target => target.Specificity)
				.SelectMany(tier => tier.SelectMany(target => byTarget[target.TargetKey].Where(candidate => candidate.TargetType == target.TargetType))
					.OrderByDescending(candidate => candidate.Priority).ThenByDescending(candidate => candidate.EffectiveFrom)
					.ThenBy(candidate => candidate.Id)).ToArray();
			batchRankedAssignments.Add(key, ranked);
		}
		return ranked;
	}

	private async Task<List<PolicyTargetKey>> GetTargetKeysAsync(
		IEmployeeGroupCandidate? employee, Guid? groupId, Guid year, CancellationToken cancellationToken)
	{
		if (batchTargets == null || employee == null)
			return await BuildTargetKeysAsync(employee, groupId, year, cancellationToken);

		var key = (year, employee.Id);
		if (!batchTargets.TryGetValue(key, out var targets))
			batchTargets[key] = targets = await BuildTargetKeysAsync(employee, groupId, year, cancellationToken);
		return targets;
	}

	private async Task<List<PolicyTargetKey>> BuildTargetKeysAsync(
		IEmployeeGroupCandidate? employee,
		Guid? groupId,
		Guid academicYearId,
		CancellationToken cancellationToken)
	{
		var targets = new List<PolicyTargetKey>();
		if (employee != null)
		{
			targets.Add(new PolicyTargetKey(HrPolicyAssignmentTargetType.Employee, employee.Id.ToString("D").ToLowerInvariant(), 100));
			if (batchGroups != null && !batchGroups.ContainsKey(academicYearId))
				batchGroups[academicYearId] = await groupRepository.GetListWithDetailsAsync(academicYearId, cancellationToken: cancellationToken);
			var groups = batchGroups != null ? batchGroups[academicYearId] : await groupRepository.GetListWithDetailsAsync(academicYearId, cancellationToken: cancellationToken);
			targets.AddRange(groups
				.Where(group => HrPolicyGroupMembership.MatchesEmployee(group, employee))
				.Select(group => new PolicyTargetKey(HrPolicyAssignmentTargetType.Group, group.Id.ToString("D").ToLowerInvariant(), 50)));
		}
		else if (groupId.HasValue)
		{
			targets.Add(new PolicyTargetKey(HrPolicyAssignmentTargetType.Group, groupId.Value.ToString("D").ToLowerInvariant(), 50));
		}

		return targets;
	}

	private sealed record PolicyTargetKey(HrPolicyAssignmentTargetType TargetType, string TargetKey, int Specificity);
}
