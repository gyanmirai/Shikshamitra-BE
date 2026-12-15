using ShikshaMitra.HR.AttendanceAndLeaves.Settings;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public sealed record LeaveRequestPolicyResolution(
	LeavePolicy LeavePolicy,
	LeavePolicyRule Rule,
	decimal RequestedUnits);
