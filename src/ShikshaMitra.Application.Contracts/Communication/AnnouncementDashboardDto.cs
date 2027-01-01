using System;
using System.Collections.Generic;

namespace ShikshaMitra.Communication;

public sealed record AnnouncementDashboardDayDto(DateOnly Date, int Count);

public sealed record AnnouncementDashboardReceiptsDto(int InAppSentCount, int ReadCount, int AcknowledgedCount);

public sealed record AnnouncementDashboardRecentDto(Guid Id, string Title, DateTimeOffset? PublishedAt, string Status);

public sealed record AnnouncementDashboardDto(
	DateOnly FromDate,
	DateOnly ToDate,
	string TimeZone,
	DateTimeOffset GeneratedAt,
	int PublishedToday,
	int ScheduledToday,
	int DraftCount,
	List<AnnouncementDashboardDayDto> PublishedDaily,
	AnnouncementDashboardReceiptsDto? Receipts,
	List<AnnouncementDashboardRecentDto> Recent);
