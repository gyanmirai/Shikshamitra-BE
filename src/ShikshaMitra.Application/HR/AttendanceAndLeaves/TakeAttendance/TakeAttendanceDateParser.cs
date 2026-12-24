using System;
using System.Globalization;
using ShikshaMitra.HR;
using Volo.Abp;

namespace ShikshaMitra.HR.AttendanceAndLeaves.TakeAttendance;

public static class TakeAttendanceDateParser
{
	private static readonly TimeZoneInfo SchoolTimeZone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata");

	public static DateTime ParseNonFutureDate(string dateString, DateTime now)
	{
		var date = ParseDate(dateString);
		EnsureNonFuture(DateOnly.FromDateTime(date), now);
		return date;
	}

	internal static void EnsureNonFuture(DateOnly date, DateTime now)
	{
		var today = TimeZoneInfo.ConvertTimeFromUtc(now.ToUniversalTime(), SchoolTimeZone).Date;
		if (date > DateOnly.FromDateTime(today))
		{
			throw new BusinessException(HRErrorCodes.TakeAttendanceFutureDateNotAllowed);
		}
	}

	public static DateTime ParseDate(string dateString)
	{
		if (DateTime.TryParseExact(dateString, ["dd-MM-yyyy", "yyyy-MM-dd"], CultureInfo.InvariantCulture,
				DateTimeStyles.None, out var result))
		{
			return DateTime.SpecifyKind(result, DateTimeKind.Unspecified);
		}

		throw new BusinessException(HRErrorCodes.AttendanceInvalidDateFormat);
	}
}
