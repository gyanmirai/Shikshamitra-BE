using System;
using ShikshaMitra.HR.WorkShifts;
using Volo.Abp;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public static class HalfDayLeaveWindowResolver
{
	public static Window Resolve(EmployeeShiftAssignment assignment, DateOnly date, LeaveShiftHalf half,
		TimeZoneInfo schoolTimeZone, string? schoolTimeZoneKey = null)
	{
		var start = assignment.StartTime;
		var end = assignment.EndTime;
		var duration = end.Ticks - start.Ticks;
		if (!assignment.Covers(date) || !Enum.IsDefined(half) || duration < 2 * TimeSpan.TicksPerSecond ||
			start.Ticks % TimeSpan.TicksPerSecond != 0 || end.Ticks % TimeSpan.TicksPerSecond != 0)
		{
			throw new BusinessException(HRErrorCodes.LeaveHalfDayBoundaryInvalid);
		}

		var halfSeconds = duration / TimeSpan.TicksPerSecond / 2;
		var midpoint = start.Add(TimeSpan.FromSeconds(halfSeconds));
		ValidateLocalBoundary(date, start, schoolTimeZone);
		ValidateLocalBoundary(date, midpoint, schoolTimeZone);
		ValidateLocalBoundary(date, end, schoolTimeZone);

		var zoneKey = schoolTimeZoneKey ?? schoolTimeZone.Id;
		return half == LeaveShiftHalf.First
			? new Window(assignment, date, half, zoneKey, start, midpoint, midpoint, end)
			: new Window(assignment, date, half, zoneKey, midpoint, end, start, midpoint);
	}

	private static void ValidateLocalBoundary(DateOnly date, TimeOnly time, TimeZoneInfo zone)
	{
		var local = date.ToDateTime(time, DateTimeKind.Unspecified);
		if (zone.IsInvalidTime(local) || zone.IsAmbiguousTime(local))
		{
			throw new BusinessException(HRErrorCodes.LeaveHalfDayBoundaryInvalid);
		}
	}

	public sealed class Window
	{
		public Guid AssignmentId { get; }
		public Guid EmployeeId { get; }
		public Guid? TenantId { get; }
		public DateOnly Date { get; }
		public LeaveShiftHalf Half { get; }
		public string SchoolTimeZoneId { get; }
		public TimeOnly LeaveStart { get; }
		public TimeOnly LeaveEnd { get; }
		public TimeOnly ExpectedWorkStart { get; }
		public TimeOnly ExpectedWorkEnd { get; }

		internal Window(EmployeeShiftAssignment assignment, DateOnly date, LeaveShiftHalf half, string schoolTimeZoneId,
			TimeOnly leaveStart, TimeOnly leaveEnd, TimeOnly expectedWorkStart, TimeOnly expectedWorkEnd)
		{
			AssignmentId = assignment.Id;
			EmployeeId = assignment.EmployeeId;
			TenantId = assignment.TenantId;
			Date = date;
			Half = half;
			SchoolTimeZoneId = schoolTimeZoneId;
			LeaveStart = leaveStart;
			LeaveEnd = leaveEnd;
			ExpectedWorkStart = expectedWorkStart;
			ExpectedWorkEnd = expectedWorkEnd;
		}
	}
}
