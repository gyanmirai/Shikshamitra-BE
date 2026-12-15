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

public partial class HrPolicyAssignmentResolver
{
	private static List<HrPolicyResolutionStep> BuildResolutionSteps(
		IReadOnlyList<PolicyTargetKey> targets,
		IReadOnlyList<HrPolicyAssignment> candidates,
		HrPolicyAssignment? winner)
	{
		var steps = new List<HrPolicyResolutionStep>();
		var orderedTargets = targets.OrderByDescending(x => x.Specificity).ToList();
		foreach (var target in orderedTargets)
		{
			var targetCandidates = candidates
				.Where(x => x.TargetType == target.TargetType && x.TargetKey == target.TargetKey)
				.OrderByDescending(x => x.Priority)
				.ThenByDescending(x => x.EffectiveFrom)
				.ThenBy(x => x.Id)
				.ToList();

			if (targetCandidates.Count == 0)
			{
				steps.Add(new HrPolicyResolutionStep(
					target.TargetType.ToString().ToLowerInvariant(),
					target.TargetType,
					target.TargetKey,
					null,
					null,
					null,
					"skipped",
					"no_assignment",
					null,
					null,
					null));
				continue;
			}

			foreach (var candidate in targetCandidates)
			{
				var isWinner = winner?.Id == candidate.Id;
				steps.Add(new HrPolicyResolutionStep(
					candidate.TargetType.ToString().ToLowerInvariant(),
					candidate.TargetType,
					candidate.TargetKey,
					candidate.TargetDisplayName,
					candidate.Id,
					candidate.Priority,
					isWinner ? "matched" : "skipped",
					GetResolutionReason(candidate, target.Specificity, winner, orderedTargets),
					candidate.PayrollPolicyId,
					candidate.AttendancePolicyId,
					candidate.LeavePolicyId));
			}
		}

		return steps;
	}

	private static string GetResolutionReason(
		HrPolicyAssignment candidate,
		int candidateSpecificity,
		HrPolicyAssignment? winner,
		IReadOnlyList<PolicyTargetKey> orderedTargets)
	{
		if (winner is null || winner.Id == candidate.Id)
		{
			return "winner";
		}

		var winnerSpecificity = orderedTargets
			.First(x => x.TargetType == winner.TargetType && x.TargetKey == winner.TargetKey)
			.Specificity;
		if (candidateSpecificity < winnerSpecificity)
		{
			return "lower_specificity";
		}

		if (candidate.Priority < winner.Priority)
		{
			return "lower_priority";
		}

		if (candidate.EffectiveFrom.Date < winner.EffectiveFrom.Date)
		{
			return "lower_effective_date";
		}

		return "deterministic_tie_breaker";
	}

	private static HrPolicyResolutionStep BuildDefaultStep(string status, string reason) =>
		new("default", null, null, "Academic year default", null, null, status, reason, null, null, null);
}
