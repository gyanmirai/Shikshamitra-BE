using System;
using System.Threading.Tasks;
using ShikshaMitra.Communication.Notifications;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Timing;

namespace ShikshaMitra.Transport;

public class TransportStaffLicenceStatus(NotificationSchoolTimeZone timeZone, IClock clock) : ITransientDependency
{
	internal const int ExpiringInDays = 30;

	internal async Task<DateTime> TodayAsync()
	{
		var now = clock.Now;
		var utc = now.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(now, DateTimeKind.Utc) : now.ToUniversalTime();
		return DateTime.SpecifyKind(TimeZoneInfo.ConvertTimeFromUtc(utc, await timeZone.GetAsync()).Date, DateTimeKind.Utc);
	}

	internal static string Evaluate(TransportStaffRole role, DateTime? expiry, DateTime today)
	{
		if (role != TransportStaffRole.Driver || expiry is null)
			return "NoExpiry";
		if (expiry.Value.Date < today)
			return "Expired";
		return expiry.Value.Date <= today.AddDays(ExpiringInDays) ? "ExpiringSoon" : "Current";
	}
}
