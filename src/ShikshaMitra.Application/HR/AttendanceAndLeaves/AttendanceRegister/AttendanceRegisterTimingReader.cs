using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.WorkShifts;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.HR.AttendanceAndLeaves.AttendanceRegister;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Linq;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public class AttendanceRegisterTimingReader(
	IEmployeeLeaveRepository leaves,
	EmployeeShiftResolver shifts,
	HrAttendanceTimeZoneStore timeZones,
	IAsyncQueryableExecuter queries) : ITransientDependency
{
	internal async Task EnrichAsync(IReadOnlyList<RegisterProjection> rows)
	{
		if (rows.Count == 0) return;

		var ids = rows.Select(row => row.EmployeeId).Distinct().ToList();
		var from = rows.Min(row => row.AttendanceDate);
		var until = rows.Max(row => row.AttendanceDate);
		var leaveRows = await queries.ToListAsync((await leaves.GetQueryableAsync())
			.Where(row => ids.Contains(row.EmployeeId) && row.Status == EmployeeLeaveStatusType.Approved &&
				row.StartDateOnly <= until && row.EndDateOnly >= from)
			.Select(row => new DatedApprovedLeave(row.StartDateOnly, row.EndDateOnly, new ApprovedAttendanceLeaveRow(
				row.Id, row.EmployeeId, row.HalfDay, row.StartDate, row.EndDate,
				row.ShiftHalf != null || row.ApprovedLeaveStart != null || row.ApprovedLeaveEnd != null ||
				row.ApprovedExpectedWorkStart != null || row.ApprovedExpectedWorkEnd != null ||
				row.ApprovedSchoolTimeZoneId != null || row.ApprovedShiftAssignmentId != null,
				row.ApprovedSchoolTimeZoneId, row.ApprovedLeaveStart, row.ApprovedLeaveEnd,
				row.ApprovedExpectedWorkStart, row.ApprovedExpectedWorkEnd, row.ShiftHalf))));
		var leaveByEmployee = leaveRows.ToLookup(row => row.Leave.EmployeeId);
		RegisterReadDiagnostics.Mark(RegisterPhase.Leave);
		var assignmentByEmployee = (await shifts.LoadAsync(ids, from, until)).ToLookup(row => row.EmployeeId);
		RegisterReadDiagnostics.Mark(RegisterPhase.Shifts);
		var defaultZone = await timeZones.ReadAsync();
		RegisterReadDiagnostics.Mark(RegisterPhase.Zone);
		var emptyDayTimings = new Dictionary<EmptyDayTimingKey, AttendanceRegisterTimingDto>();
		foreach (var row in rows)
		{
			var shift = GetSingleAssignment(assignmentByEmployee[row.EmployeeId], row.AttendanceDate);
			var approved = leaveByEmployee.Contains(row.EmployeeId)
				? leaveByEmployee[row.EmployeeId]
					.Where(leave => leave.Start <= row.AttendanceDate && leave.End >= row.AttendanceDate)
					.Select(leave => leave.Leave).ToArray()
				: Array.Empty<ApprovedAttendanceLeaveRow>();
			row.RequiresExplicitPunchEdit = AttendancePunchEditProtection.HasAcceptedAttendanceEvidence(row.Attendance) ||
				approved.Any(leave => leave.HasShiftRelativeEvidence);
			var noWork = row.IsHoliday || row.Calendar.IsWeeklyOff;
			if (row.Attendance is null && approved.Length == 0)
			{
				// These rows have no saved school zone or punch evidence and share the request's default zone.
				var key = new EmptyDayTimingKey(row.AttendanceDate, shift?.StartTime, shift?.EndTime,
					row.CaptureMode == AttendanceCaptureMode.ManualStatus, row.Calendar.Policy?.EarlyExitEnabled, noWork, row.Calendar.Issue);
				if (!emptyDayTimings.TryGetValue(key, out var timing))
				{
					timing = AttendanceRegisterTimingCalculator.Calculate(row, shift,
						approved, defaultZone, row.Calendar.Policy, noWork, row.Calendar.Issue);
					emptyDayTimings.Add(key, timing);
				}
				row.Timing = timing;
			}
			else
			{
				row.Timing = AttendanceRegisterTimingCalculator.Calculate(row, shift,
					approved, defaultZone, row.Calendar.Policy, noWork, row.Calendar.Issue);
			}
		}
	}

	private readonly record struct EmptyDayTimingKey(DateOnly Date, TimeOnly? Start, TimeOnly? End,
		bool StatusOnly, bool? EarlyExitEnabled, bool NoWork, string? PolicyIssue);

	private static EmployeeShiftAssignment? GetSingleAssignment(IEnumerable<EmployeeShiftAssignment> assignments, DateOnly date)
	{
		EmployeeShiftAssignment? matched = null;
		foreach (var assignment in assignments)
		{
			if (!assignment.Covers(date)) continue;
			if (matched is not null) return null;
			matched = assignment;
		}
		return matched;
	}

	private sealed record DatedApprovedLeave(DateOnly Start, DateOnly End, ApprovedAttendanceLeaveRow Leave);
}
