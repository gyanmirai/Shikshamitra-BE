using System;
using ShikshaMitra.HR.AttendanceAndLeaves.TakeAttendance;

namespace ShikshaMitra.HR.Payroll.AttendanceImports;

internal sealed record NormalizedAttendanceImportSaveEntry(
	Guid RowId,
	DateOnly AttendanceDate,
	ParsedTakeAttendanceEntry Entry);
