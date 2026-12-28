using ShikshaMitra.HR.Employees;

namespace ShikshaMitra.HR.AttendanceAndLeaves.TakeAttendance;

public sealed record TakeAttendanceSavedEntry(
	IAttendanceEmployee Employee,
	EmployeeAttendance Attendance,
	bool AttendanceFactsChanged = true,
	bool HadAcceptedHalfDay = false);
