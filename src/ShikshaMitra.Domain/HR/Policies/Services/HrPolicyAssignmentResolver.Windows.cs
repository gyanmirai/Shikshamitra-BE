using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Common;
using ShikshaMitra.HR.Employees;

namespace ShikshaMitra.HR.Policies;

public sealed record HrPolicyImpactEmployee(
	Guid Id, string EmployeeCode, string? FirstName, string? LastName, Guid RoleId, string? Department,
	EmployeeGroupType? EmployeeGroup, GenderType? GenderType, DateOnly? DateOfJoining, DateTime CreationTime,
	EmployeeStatusType? EmployeeStatusType, DateOnly? StatusEffectiveDate) : IEmployeeGroupCandidate
{
	public string EmployeeName => string.Join(" ", new[] { FirstName, LastName }.Where(x => !string.IsNullOrWhiteSpace(x)));
}

public sealed record HrPolicyAssignmentWindow(Guid EmployeeId, DateTime From, DateTime To, HrPolicyAssignment? Winner);

public partial class HrPolicyAssignmentResolver
{
	// The winner can change on assignment boundaries and membership changes.
	// Rank the candidates once per employee with the same cache used by daily attendance.
	public async Task<List<HrPolicyAssignmentWindow>> ResolveWindowsAsync(
		IReadOnlyList<HrPolicyImpactEmployee> employees, Guid year, DateTime start, DateTime end, CancellationToken cancellationToken)
	{
		using var batch = BeginReadBatch((start, end));
		var windows = new List<HrPolicyAssignmentWindow>();
		foreach (var employee in employees)
		{
			cancellationToken.ThrowIfCancellationRequested();
			var joined = employee.DateOfJoining?.ToDateTime(TimeOnly.MinValue) ?? employee.CreationTime.Date;
			var from = joined > start ? joined : start;
			var to = employee.EmployeeStatusType is not (null or EmployeeStatusType.Active) &&
				employee.StatusEffectiveDate is { } exit && exit < DateOnly.FromDateTime(end)
				? exit.ToDateTime(TimeOnly.MinValue) : end;
			if (from > to) continue;
			var ranked = await GetRankedCandidatesAsync(employee, year, (start, end), cancellationToken);
			var boundaries = ranked.Rows.Select(x => x.EffectiveFrom.Date)
				.Concat(ranked.Membership.ChangeDates)
				.Concat(ranked.Rows.Where(x => x.EffectiveTo.HasValue && x.EffectiveTo.Value.Date < to)
					.Select(x => x.EffectiveTo!.Value.Date.AddDays(1)))
				.Where(date => date > from && date <= to).Distinct().Order();
			var winner = EffectiveAssignment(ranked, from);
			foreach (var date in boundaries)
			{
				var next = EffectiveAssignment(ranked, date);
				if (next == winner) continue;
				windows.Add(new(employee.Id, from, date.AddDays(-1), winner));
				from = date;
				winner = next;
			}
			windows.Add(new(employee.Id, from, to, winner));
		}
		return windows;
	}
}
