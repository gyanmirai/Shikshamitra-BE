using System;
using System.Globalization;
using ShikshaMitra.HR;
using Volo.Abp;

namespace ShikshaMitra.HR.AttendanceAndLeaves.TakeAttendance;

public static class TakeAttendanceDateParser
{
	public static DateTime ParseNonFutureDate(string dateString, DateOnly today)
	{
		var date = ParseDate(dateString);
		EnsureNonFuture(DateOnly.FromDateTime(date), today);
		return date;
	}

	internal static void EnsureNonFuture(DateOnly date, DateOnly today)
	{
		if (date > today)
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
