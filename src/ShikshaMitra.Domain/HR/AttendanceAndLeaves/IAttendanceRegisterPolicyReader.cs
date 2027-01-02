using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using ShikshaMitra.Groups;
using ShikshaMitra.HR.Policies;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public interface IAttendanceRegisterPolicyReader
{
	// A null result requires the normal dated assignment and membership resolver.
	Task<AttendanceRegisterPolicies?> TryReadAsync(Guid employeeId, DateOnly start, DateOnly end, bool sharedHolidays);
}

public sealed record AttendanceRegisterRule(AttendancePolicy Policy, WorkCalendarPolicy Calendar);

public sealed record AttendanceRegisterPolicies(AttendanceRegisterRule Default, AttendanceRegisterAssignments? Dated = null);

public sealed record AttendanceRegisterAssignments(
	IReadOnlyList<HrPolicyAssignment> Assignments,
	IReadOnlyDictionary<Guid, AttendanceRegisterRule> Rules,
	IReadOnlyList<Group> Groups,
	IReadOnlyList<HrPolicyGroupChange> Changes);
