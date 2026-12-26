using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Threading.Tasks;
using ShikshaMitra.HR.AttendanceAndLeaves.LeaveManagementInfo;
using ShikshaMitra.HR.Employees;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Linq;
using Volo.Abp.Timing;
using Volo.Abp.Users;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

/// <summary>Leave waiting for a decision and approved absences, within the leave list's staff scopes.</summary>
public class LeaveTeamOverviewReader(
	IEmployeeLeaveRepository leaves,
	IEmployeeRepository employees,
	LeaveActorAccessService access,
	EmploymentPersonReader people,
	ICurrentUser currentUser,
	IClock clock,
	IAsyncQueryableExecuter queries) : ITransientDependency
{
	private const int SoonDays = 2;
	private const int PendingLimit = 5;
	private static readonly TimeSpan SchoolOffset = TimeSpan.FromMinutes(330);

	public async Task<LeaveTeamOverviewDto> ReadAsync(int windowDays, int upcomingLimit)
	{
		var (now, today, legacy, marked, pending, approved, summary) = await ReadFiguresAsync(windowDays, upcomingLimit);
		var waiting = summary.PendingCount == 0 ? [] : await queries.ToListAsync(pending
			.OrderBy(x => x.StartDateOnly).ThenBy(x => x.CreationTime).ThenBy(x => x.Id)
			.Take(PendingLimit).Select(LeaveRow.Projection));
		return new(today, now, await CountStaffAsync(legacy, marked, today), summary.PendingCount, summary.OldestPendingDays,
			summary.PendingStartingSoon, summary.AwayToday, waiting.Select(ToAbsence).ToList(), summary.UpcomingCount, summary.Upcoming,
			Enumerable.Range(0, windowDays).Select(offset => CountDay(approved, today.AddDays(offset))).ToList());
	}

	/// <summary>The same figures without the lists and counts that only the team page shows.</summary>
	/// <param name="windowDays">Days covered by the approved leave, including today.</param>
	/// <param name="upcomingLimit">Most approved requests to list. The count always covers all of them.</param>
	internal async Task<LeaveTeamSummary> ReadSummaryAsync(int windowDays, int upcomingLimit) =>
		(await ReadFiguresAsync(windowDays, upcomingLimit)).Summary;

	private async Task<Figures> ReadFiguresAsync(int windowDays, int upcomingLimit)
	{
		var now = new DateTimeOffset(clock.Now.ToUniversalTime());
		var today = SchoolDate(now);
		var soon = today.AddDays(SoonDays);
		var lastDay = today.AddDays(windowDays - 1);
		var (legacy, marked) = await access.ResolveStaffReadScopesAsync();
		var own = await people.ReadOwnRecordIdsAsync(currentUser.GetId());
		var visible = await leaves.GetStaffReadQueryAsync(legacy, marked);

		// A reviewed request still needs a decision. Nobody decides their own, so it is not work waiting for this person.
		var pending = visible.Where(x => (x.Status == EmployeeLeaveStatusType.Pending || x.Status == EmployeeLeaveStatusType.Reviewed) &&
			!own.Contains(x.EmployeeId));
		var totals = await queries.FirstOrDefaultAsync(pending.GroupBy(_ => 1).Select(rows => new
		{
			Count = rows.Count(),
			Oldest = rows.Min(x => x.CreationTime),
			StartingSoon = rows.Count(x => x.StartDateOnly <= soon)
		}));
		var approved = await queries.ToListAsync(visible
			.Where(x => x.Status == EmployeeLeaveStatusType.Approved && x.StartDateOnly <= lastDay && x.EndDateOnly >= today)
			.OrderBy(x => x.StartDateOnly).ThenBy(x => x.EndDateOnly).ThenBy(x => x.Id)
			.Select(LeaveRow.Projection));
		return new(now, today, legacy, marked, pending, approved, new(totals?.Count ?? 0,
			totals is null ? null : Math.Max(0, today.DayNumber - SchoolDate(new DateTimeOffset(totals.Oldest)).DayNumber),
			totals?.StartingSoon ?? 0, CountDay(approved, today).Away,
			approved.Count, approved.Take(upcomingLimit).Select(ToAbsence).ToList()));
	}

	private async Task<int> CountStaffAsync(
		IReadOnlyCollection<Guid>? legacy, IReadOnlyCollection<Guid>? marked, DateOnly today)
	{
		var staff = (await employees.GetQueryableAsync()).ApplyAttendanceDateEligibility(today);
		if (legacy is not null && marked is not null)
		{
			var readable = legacy.Union(marked).ToList();
			staff = staff.Where(x => readable.Contains(x.Id));
		}
		return await queries.CountAsync(staff);
	}

	private static LeaveTeamDayDto CountDay(List<LeaveRow> approved, DateOnly date)
	{
		var away = approved.Where(x => x.From <= date && x.To >= date).GroupBy(x => x.EmployeeId).ToList();
		return new(date, away.Count, away.Count(rows => rows.All(x => x.HalfDay)));
	}

	private static LeaveTeamAbsenceDto ToAbsence(LeaveRow row) => new(
		row.Id, row.EmployeeId,
		string.Join(" ", new[] { row.FirstName, row.MiddleName, row.LastName }.Where(x => !string.IsNullOrWhiteSpace(x))),
		row.Department, row.From, row.To, row.HalfDay);

	private static DateOnly SchoolDate(DateTimeOffset time) => DateOnly.FromDateTime(time.ToOffset(SchoolOffset).DateTime);

	private sealed record Figures(
		DateTimeOffset Now, DateOnly Today, IReadOnlyCollection<Guid>? Legacy, IReadOnlyCollection<Guid>? Marked,
		IQueryable<EmployeeLeave> Pending, List<LeaveRow> Approved, LeaveTeamSummary Summary);

	private sealed record LeaveRow(
		Guid Id, Guid EmployeeId, string? FirstName, string? MiddleName, string? LastName, string? Department,
		DateOnly From, DateOnly To, bool HalfDay)
	{
		internal static readonly Expression<Func<EmployeeLeave, LeaveRow>> Projection = leave => new LeaveRow(
			leave.Id, leave.EmployeeId, leave.Employee!.FirstName, leave.Employee.MiddleName, leave.Employee.LastName,
			leave.Employee.Department, leave.StartDateOnly, leave.EndDateOnly, leave.HalfDay);
	}
}

internal sealed record LeaveTeamSummary(
	int PendingCount, int? OldestPendingDays, int PendingStartingSoon, int AwayToday,
	int UpcomingCount, List<LeaveTeamAbsenceDto> Upcoming);
