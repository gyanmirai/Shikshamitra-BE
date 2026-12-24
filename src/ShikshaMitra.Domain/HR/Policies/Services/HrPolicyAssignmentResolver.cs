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
	private sealed record GroupData(Dictionary<string, Func<IEmployeeGroupCandidate, bool>> Groups, ILookup<Guid, HrPolicyGroupChange> Changes);
	private sealed record TargetSet(List<PolicyTargetKey> All, DatedPolicyMembership? Membership);
	private sealed record Ranked(HrPolicyAssignment[] Rows, DatedPolicyMembership Membership);
	private Dictionary<Guid, GroupData>? batchGroups;
	private Dictionary<(Guid, DateTime), List<HrPolicyAssignment>>? batchAssignments;
	private Dictionary<Guid, ILookup<string, HrPolicyAssignment>>? batchAssignmentsByTarget;
	private Dictionary<(Guid Year, Guid Employee), TargetSet>? batchTargets;
	private Dictionary<(Guid Year, Guid Employee), Ranked>? batchRankedAssignments;
	private (DateTime Start, DateTime End)? batchPeriod;
	private PageAssignments? pageAssignments;

	internal bool HasSameBatchAttendancePolicy(Guid employeeId, Guid yearId, DateTime previous, DateTime next)
	{
		if (batchPeriod is not { } period || previous < period.Start || next > period.End || previous > next ||
			batchRankedAssignments == null || !batchRankedAssignments.TryGetValue((yearId, employeeId), out var ranked))
			return false;

		return EffectiveAssignment(ranked, previous)?.AttendancePolicyId == EffectiveAssignment(ranked, next)?.AttendancePolicyId;
	}

	private static HrPolicyAssignment? EffectiveAssignment(Ranked candidates, DateTime date)
	{
		var groups = candidates.Membership.On(DateOnly.FromDateTime(date));
		foreach (var candidate in candidates.Rows)
			if (candidate.IsEffectiveOn(date) && (candidate.TargetType == HrPolicyAssignmentTargetType.Employee ||
				groups.Contains(candidate.TargetKey))) return candidate;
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
		batchTargets = new();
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
		// The cached membership query only covers the original employees and dates.
		using var isolated = employee != null && (pageAssignments != null && !pageAssignments.Ids.Contains(employee.Id) ||
			batchPeriod is { } window && (date < window.Start || date > window.End)) ? BeginReadBatch() : null;
		if (employee is not null && !includeSteps && proposedAssignment is null && replacedAssignmentId is null &&
			batchPeriod is { } period && date >= period.Start && date <= period.End && batchRankedAssignments is not null)
		{
			var ranked = await GetRankedCandidatesAsync(employee, academicYearId, period, cancellationToken);
			return new HrPolicyAssignmentResolution(EffectiveAssignment(ranked, date), []);
		}

		var all = await GetTargetKeysAsync(employee, groupId, academicYearId, cancellationToken);
		var matched = all.Membership?.On(DateOnly.FromDateTime(date));
		var targets = matched == null ? all.All :
			all.All.Where(x => x.TargetType == HrPolicyAssignmentTargetType.Employee || matched.Contains(x.TargetKey)).ToList();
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
