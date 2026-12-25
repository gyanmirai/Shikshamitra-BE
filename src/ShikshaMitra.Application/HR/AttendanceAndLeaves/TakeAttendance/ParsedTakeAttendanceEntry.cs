using System;
using System.Collections.Generic;
using ShikshaMitra.Common;

namespace ShikshaMitra.HR.AttendanceAndLeaves.TakeAttendance;

public sealed record ParsedTakeAttendanceEntry(
	Guid EmployeeId,
	AttendancePunchCommandDto Entry,
	EmployeeAttendanceStatusType? Status,
	bool FromImportLog = false,
	DateTimeOffset? LegacyIn = null,
	DateTimeOffset? LegacyOut = null,
	IReadOnlyCollection<AttendancePolicyEvaluationPunchContext>? MonthContext = null,
	string? HolidayWorkReason = null);
