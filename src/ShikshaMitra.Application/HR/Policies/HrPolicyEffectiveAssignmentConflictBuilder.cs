using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.Employees;
using Volo.Abp.DependencyInjection;
using static ShikshaMitra.HR.Policies.HrPolicyAssignmentProjection;

namespace ShikshaMitra.HR.Policies;

public class HrPolicyEffectiveAssignmentConflictBuilder(
	HrPolicyEffectiveAssignmentLookupReader lookupReader) : ITransientDependency
{
	public async Task<List<HrPolicyEffectiveAssignmentConflictDto>> BuildAsync(
		HrPolicyAssignmentTargetType targetType,
		string targetKey,
		CreateUpdateHrPolicyAssignmentDto proposed,
		IQueryable<Employee> affectedEmployees,
		Guid? proposedAssignmentId = null)
	{
		if (targetType != HrPolicyAssignmentTargetType.Group || !Guid.TryParse(targetKey, out var proposedGroupId))
		{
			return [];
		}

		var lookup = await lookupReader.ReadAsync(proposed, affectedEmployees, proposedGroupId, proposedAssignmentId);
		if (lookup.ProposedGroup == null)
		{
			return [];
		}

		var start = proposed.EffectiveFrom.Date;

		var conflicts = new List<HrPolicyEffectiveAssignmentConflictDto>();
		var matchers = lookup.GroupMap.Values.ToDictionary(g => g.Id.ToString("D"), HrPolicyGroupMembership.BuildMatcher);
		var end = proposed.EffectiveTo?.Date ?? DateTime.MaxValue.Date;
		var byTarget = lookup.ActiveAssignments.ToLookup(x => x.TargetKey, StringComparer.OrdinalIgnoreCase);
		foreach (var employee in lookup.Employees)
		{
			var current = matchers.Where(x => x.Value(employee)).Select(x => x.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
			var membership = new DatedPolicyMembership(current, lookup.Changes[employee.Id]);
			var possible = membership.AllKeys.Append(employee.Id.ToString("D")).ToHashSet(StringComparer.OrdinalIgnoreCase);
			var assignments = possible.SelectMany(key => byTarget[key]).ToList();
			var boundaries = assignments.Select(x => x.EffectiveFrom.Date).Concat(membership.ChangeDates)
				.Append(start).Where(d => d >= start && d <= end).Distinct().Order();
			foreach (var date in boundaries)
			{
				var groups = membership.On(DateOnly.FromDateTime(date));
				if (!groups.Contains(targetKey)) continue;
				var candidates = BuildCandidates(employee, date, targetKey, proposed, assignments, groups,
					lookup.PayrollNames, lookup.AttendanceNames);
				if (candidates.Count <= 1) continue;

				conflicts.Add(new HrPolicyEffectiveAssignmentConflictDto
				{
					EmployeeId = employee.Id,
					EmployeeCode = employee.EmployeeCode,
					EmployeeName = employee.EmployeeName,
					Date = date,
					WinningAssignment = MarkWinner(candidates),
					CandidateAssignments = candidates
				});
				break;
			}
		}
		return conflicts;
	}

	private static List<HrPolicyEffectiveAssignmentCandidateDto> BuildCandidates(
		HrPolicyImpactEmployee employee,
		DateTime date,
		string targetKey,
		CreateUpdateHrPolicyAssignmentDto proposed,
		IReadOnlyCollection<HrPolicyAssignment> activeAssignments,
		HashSet<string> groups,
		IReadOnlyDictionary<Guid, string> payrollNames,
		IReadOnlyDictionary<Guid, string> attendanceNames)
	{
		var candidates = new List<HrPolicyEffectiveAssignmentCandidateDto>();
		candidates.Add(MapCandidate(
			null,
			HrPolicyAssignmentTargetType.Group,
			targetKey,
			proposed.TargetDisplayName,
			proposed.PayrollPolicyId,
			proposed.AttendancePolicyId,
			proposed.EffectiveFrom,
			proposed.EffectiveTo,
			proposed.Priority,
			payrollNames,
			attendanceNames));

		foreach (var assignment in activeAssignments)
		{
			if (!assignment.IsEffectiveOn(date) || !MatchesEmployee(assignment, employee, groups))
			{
				continue;
			}

			candidates.Add(MapCandidate(
				assignment.Id,
				assignment.TargetType,
				assignment.TargetKey,
				assignment.TargetDisplayName,
				assignment.PayrollPolicyId,
				assignment.AttendancePolicyId,
				assignment.EffectiveFrom,
				assignment.EffectiveTo,
				assignment.Priority,
				payrollNames,
				attendanceNames));
		}

		return candidates;
	}

	private static bool MatchesEmployee(
		HrPolicyAssignment assignment,
		HrPolicyImpactEmployee employee,
		HashSet<string> groups) => assignment.TargetType switch
	{
		HrPolicyAssignmentTargetType.Employee =>
			string.Equals(assignment.TargetKey, employee.Id.ToString("D"), StringComparison.OrdinalIgnoreCase),
		HrPolicyAssignmentTargetType.Group => groups.Contains(assignment.TargetKey),
		_ => false
	};

	private static HrPolicyEffectiveAssignmentCandidateDto MarkWinner(List<HrPolicyEffectiveAssignmentCandidateDto> candidates)
	{
		var winner = candidates
			.OrderByDescending(x => string.Equals(x.TargetType, "employee", StringComparison.OrdinalIgnoreCase) ? 100 : 50)
			.ThenByDescending(x => x.Priority)
			.ThenByDescending(x => x.EffectiveFrom)
			.ThenBy(x => x.AssignmentId ?? Guid.Empty)
			.First();

		foreach (var candidate in candidates)
		{
			candidate.Status = ReferenceEquals(candidate, winner) ? "matched" : "skipped";
			candidate.SkipReason = GetSkipReason(candidate, winner);
		}

		return winner;
	}

	private static string GetSkipReason(
		HrPolicyEffectiveAssignmentCandidateDto candidate,
		HrPolicyEffectiveAssignmentCandidateDto winner)
	{
		if (ReferenceEquals(candidate, winner))
		{
			return "winner";
		}

		var candidateSpecificity = GetSpecificity(candidate.TargetType);
		var winnerSpecificity = GetSpecificity(winner.TargetType);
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

	private static int GetSpecificity(string targetType) =>
		string.Equals(targetType, "employee", StringComparison.OrdinalIgnoreCase) ? 100 : 50;
}
