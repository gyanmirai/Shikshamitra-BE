using System;

namespace ShikshaMitra.TenantSettings.AcademicSetups.EducationBoards;

public static class EducationBoardCalendarDate
{
	private static readonly TimeZoneInfo SchoolZone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata");

	// Older board dates were stored as instants at school-local midnight. Recover
	// that calendar day while keeping UTC-midnight calendar dates stable.
	public static DateTime FromStored(DateTime value)
	{
		var utc = value.Kind == DateTimeKind.Local
			? value.ToUniversalTime()
			: DateTime.SpecifyKind(value, DateTimeKind.Utc);
		return DateTime.SpecifyKind(TimeZoneInfo.ConvertTimeFromUtc(utc, SchoolZone).Date, DateTimeKind.Utc);
	}
}
