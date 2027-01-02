using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.Groups;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.TenantSettings.AcademicYears;
using Volo.Abp.DependencyInjection;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.Threading;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public class EfCoreAttendanceRegisterPolicyReader(
	IDbContextProvider<ShikshaMitraDbContext> contexts,
	ICancellationTokenProvider cancellation) : IAttendanceRegisterPolicyReader, ITransientDependency, IUnitOfWorkEnabled
{
	public async Task<AttendanceRegisterPolicies?> TryReadAsync(Guid employeeId, DateOnly start, DateOnly end, bool sharedHolidays)
	{
		var db = await contexts.GetDbContextAsync();
		// Count defaults before rejecting a missing or inactive calendar.
		var rows = await Candidates(db, employeeId, start, end).ToListAsync(cancellation.Token);
		if (rows is not [{ Calendar: { Status: HrPolicyStatus.Active } work } row] ||
			work.AcademicYearId != row.Policy.AcademicYearId) return null;
		var regular = new AttendanceRegisterRule(row.Policy, work);
		if (!row.DifferentAssignment) return new(regular);
		if (!sharedHolidays) return null;

		// Include assignments back to the default. A direct assignment always beats a group.
		var year = row.Policy.AcademicYearId;
		var first = start.ToDateTime(TimeOnly.MinValue);
		var through = PayrollRunRules.GetPayrollPolicyResolutionDate(end.Year, end.Month);
		var employeeKey = employeeId.ToString("D");
		var assignments = await db.Set<HrPolicyAssignment>().AsNoTracking()
			.Where(a => a.AcademicYearId == year && a.IsActive && a.EffectiveFrom <= through &&
				(!a.EffectiveTo.HasValue || a.EffectiveTo >= first) &&
				(a.TargetType == HrPolicyAssignmentTargetType.Group ||
					a.TargetType == HrPolicyAssignmentTargetType.Employee && a.TargetKey == employeeKey))
			.ToListAsync(cancellation.Token);
		var policyIds = assignments.Select(a => a.AttendancePolicyId).Where(id => id != regular.Policy.Id).Distinct().ToArray();
		var alternatives =
			from policy in db.Set<AttendancePolicy>().AsNoTracking()
			where policy.AcademicYearId == year && policy.Status == HrPolicyStatus.Active && Enumerable.Contains(policyIds, policy.Id)
			join calendar in db.Set<WorkCalendarPolicy>() on policy.WorkCalendarPolicyId equals calendar.Id
			where calendar.AcademicYearId == year && calendar.Status == HrPolicyStatus.Active
			select new AttendanceRegisterRule(policy, calendar);
		var rules = await alternatives.ToDictionaryAsync(rule => rule.Policy.Id, cancellation.Token);
		// Preserve per-day errors and school holiday fallback when a reference is missing or inactive.
		if (rules.Count != policyIds.Length) return null;
		rules.Add(regular.Policy.Id, regular);

		var groupIds = assignments.Where(a => a.TargetType == HrPolicyAssignmentTargetType.Group)
			.Select(a => Guid.TryParse(a.TargetKey, out var id) ? id : Guid.Empty).Distinct().ToArray();
		if (groupIds.Length == 0) return new(regular, new(assignments, rules, [], []));
		// At most one member per group is joined with its employee rules. No student or peer records.
		var groups = await db.Set<Group>().AsNoTracking().AsSingleQuery()
			.Where(g => g.AcademicYearId == year && Enumerable.Contains(groupIds, g.Id))
			.Include(g => g.EmployeeRules.Where(r => r.SelectionType == GroupSelectionType.RuleBased))
			.Include(g => g.Members.Where(m => m.MemberType == GroupMemberType.Employee && m.MemberId == employeeId))
			.ToListAsync(cancellation.Token);
		// Roll current membership backwards, including later changes and groups since removed.
		var changes = await db.Set<HrPolicyGroupChange>().AsNoTracking()
			.Where(c => c.TenantId == row.Policy.TenantId && c.AcademicYearId == year &&
				c.EmployeeId == employeeId && c.EffectiveFrom > start &&
				Enumerable.Contains(groupIds, c.GroupId))
			.ToListAsync(cancellation.Token);
		return new(regular, new(assignments, rules, groups, changes));
	}

	public static ValueTask PreparePlanAsync(ShikshaMitraDbContext db, Guid employeeId, DateOnly start, DateOnly end,
		CancellationToken token) => AttendanceSummaryRead.PrepareAsync(Candidates(db, employeeId, start, end), token);

	private sealed record Candidate(AttendancePolicy Policy, WorkCalendarPolicy? Calendar, bool DifferentAssignment);

	private static IQueryable<Candidate> Candidates(ShikshaMitraDbContext db, Guid employeeId, DateOnly start, DateOnly end)
	{
		var employeeKey = employeeId.ToString("D");
		var first = start.ToDateTime(TimeOnly.MinValue);
		var through = PayrollRunRules.GetPayrollPolicyResolutionDate(end.Year, end.Month);
		var years = db.Set<AcademicYear>().Where(y => y.StartDate <= through && y.EndDate >= first);
		// Identical holiday names or capture modes alone do not prove identical timing rules.
		// Only skip membership resolution if every possible winner is the default policy itself.
		var candidates =
			from year in years
			where year.StartDate <= first && year.EndDate >= through && !years.Any(y => y.Id != year.Id)
			join policy in db.Set<AttendancePolicy>() on year.Id equals policy.AcademicYearId
			where policy.IsDefault && policy.Status == HrPolicyStatus.Active
			join calendar in db.Set<WorkCalendarPolicy>() on policy.WorkCalendarPolicyId equals calendar.Id into calendars
			from calendar in calendars.DefaultIfEmpty()
			select new Candidate(policy, calendar,
				db.Set<HrPolicyAssignment>().Any(a => a.AcademicYearId == year.Id && a.IsActive &&
					a.EffectiveFrom <= through && (!a.EffectiveTo.HasValue || a.EffectiveTo >= first) &&
					// Group membership can change during the period. Only other employees are disjoint.
					(a.TargetType != HrPolicyAssignmentTargetType.Employee || a.TargetKey == employeeKey) &&
					a.AttendancePolicyId != policy.Id));
		return candidates.AsNoTracking().Take(2);
	}
}
