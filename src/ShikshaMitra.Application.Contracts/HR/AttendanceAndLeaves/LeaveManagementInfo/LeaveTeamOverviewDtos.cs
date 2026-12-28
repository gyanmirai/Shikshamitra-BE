using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace ShikshaMitra.HR.AttendanceAndLeaves.LeaveManagementInfo;

/// <summary>Who is away and when. Never carries the leave reason, remarks or attachment.</summary>
public sealed record LeaveTeamAbsenceDto(
	Guid LeaveId, Guid EmployeeId, string Name, string? Department, DateOnly From, DateOnly To, bool HalfDay);

/// <param name="Away">Staff with approved leave on the date, including those away for half the day.</param>
/// <param name="HalfDay">The part of Away with only half-day leave.</param>
public sealed record LeaveTeamDayDto(DateOnly Date, int Away, int HalfDay);

/// <param name="UpcomingCount">Approved requests in the days covered, before the list is shortened.</param>
public sealed record LeaveTeamOverviewDto(
	DateOnly AsOfDate,
	DateTimeOffset GeneratedAt,
	int StaffCount,
	int PendingCount,
	int? OldestPendingDays,
	int PendingStartingSoon,
	int AwayToday,
	List<LeaveTeamAbsenceDto> Pending,
	int UpcomingCount,
	List<LeaveTeamAbsenceDto> Upcoming,
	List<LeaveTeamDayDto> Days);

public interface ILeaveTeamOverviewAppService
{
	Task<LeaveTeamOverviewDto> GetAsync();
}
