using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public sealed record AttendanceSummaryCalendar(AttendanceCaptureMode Mode, IReadOnlyDictionary<DateOnly, string> Holidays);

public interface IAttendanceSummaryCalendarReader
{
	// Null means the register must resolve employee and date specific rules.
	Task<AttendanceSummaryCalendar?> TryReadSharedAsync(DateOnly start, DateOnly end);
}
