using System;
using System.Data;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Communication;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Constants.Permissions;
using Volo.Abp;
using Volo.Abp.Uow;
using Volo.Abp.Validation;

namespace ShikshaMitra.Application.Communication;

public partial class CommunicationAppService
{
	private static readonly CommunicationDeliveryStatus[] ConfirmedDeliveryStatuses =
	[
		CommunicationDeliveryStatus.Delivered,
		CommunicationDeliveryStatus.Read,
		CommunicationDeliveryStatus.Replied,
		CommunicationDeliveryStatus.Acknowledged
	];

	private static readonly CommunicationDeliveryStatus[] DeliveryExceptionStatuses =
	[
		CommunicationDeliveryStatus.Failed,
		CommunicationDeliveryStatus.Bounced,
		CommunicationDeliveryStatus.Skipped
	];

	public async Task<CommunicationDeliveryPerformanceDto> GetDeliveryPerformanceAsync(Guid academicYearId,
		DateOnly? fromDate = null, DateOnly? toDate = null)
	{
		await CheckPolicyAsync(ShikshaMitraSubmodulePermissions.Communication.Dashboard.View);
		using var archivedParents = DataFilter.Disable<ISoftDelete>();
		var zone = await LazyServiceProvider.LazyGetRequiredService<NotificationSchoolTimeZone>().GetAsync();
		var now = DateTimeOffset.UtcNow;
		var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
		var (firstDay, lastDay) = ResolveDashboardActivityRange(today, fromDate, toDate);
		var totalDays = lastDay.DayNumber - firstDay.DayNumber + 1;
		var boundaries = Enumerable.Range(0, totalDays + 1)
			.Select(index => DeliveryDayBoundary(firstDay.AddDays(index), zone)).ToArray();
		// The default period still uses one grouped query. Multiple windows share a snapshot because
		// delivery statuses can change during a read of a longer activity period.
		using var snapshot = totalDays > 7 ? UnitOfWorkManager.Begin(new AbpUnitOfWorkOptions
		{
			IsTransactional = true,
			IsolationLevel = IsolationLevel.Serializable
		}, requiresNew: true) : null;
		// The report covers the whole academic year population, including attempts without a recipient snapshot.
		var attempts = (await GetGenericPayloadQueriesAsync(academicYearId, requireYearWideScope: true)).Attempts;

		var result = new CommunicationDeliveryPerformanceDto
		{
			FromDate = firstDay,
			ToDate = lastDay,
			TimeZone = TimeZoneInfo.TryConvertWindowsIdToIanaId(zone.Id, out var ianaZone) ? ianaZone : zone.Id,
			GeneratedAt = now,
			Daily = Enumerable.Range(0, totalDays)
				.Select(index => new CommunicationDailyDeliveryDto { Date = firstDay.AddDays(index) }).ToList(),
			Channels = Enum.GetValues<CommunicationChannelType>()
				.Select(channel => new CommunicationChannelDeliveryDto { Channel = channel }).ToList()
		};
		var channels = result.Channels.ToDictionary(channel => channel.Channel);
		foreach (var (offset, start, day1, day2, day3, day4, day5, day6, end) in DashboardActivityWindows(boundaries))
		{
			var rows = await AsyncExecuter.ToListAsync(attempts
				.Where(attempt => attempt.CreationTime >= start && attempt.CreationTime < end)
				.GroupBy(attempt => new
				{
					attempt.Channel,
					attempt.Status,
					Day = attempt.CreationTime < day1 ? 0
						: attempt.CreationTime < day2 ? 1
						: attempt.CreationTime < day3 ? 2
						: attempt.CreationTime < day4 ? 3
						: attempt.CreationTime < day5 ? 4
						: attempt.CreationTime < day6 ? 5 : 6
				})
				.Select(group => new { group.Key.Channel, group.Key.Status, group.Key.Day, Count = group.Count() }));
			foreach (var row in rows)
			{
				var outcome = GetDeliveryOutcome(row.Status);
				AddDeliveryCounts(result.Totals, outcome, row.Count);
				AddDeliveryCounts(result.Daily[offset + row.Day], outcome, row.Count);
				if (!channels.TryGetValue(row.Channel, out var channel))
				{
					channel = new CommunicationChannelDeliveryDto { Channel = row.Channel };
					channels.Add(row.Channel, channel);
					result.Channels.Add(channel);
				}
				AddDeliveryCounts(channel, outcome, row.Count);
			}
		}
		if (snapshot != null)
			await snapshot.CompleteAsync();
		return result;
	}

	private static DateTime DeliveryDayBoundary(DateOnly day, TimeZoneInfo zone) =>
		NotificationDeliveryTimingPolicy.Boundary(day.ToDateTime(TimeOnly.MinValue), zone, later: false).UtcDateTime;

	private static CommunicationDeliveryOutcome GetDeliveryOutcome(CommunicationDeliveryStatus status)
	{
		if (ConfirmedDeliveryStatuses.Contains(status)) return CommunicationDeliveryOutcome.Confirmed;
		return DeliveryExceptionStatuses.Contains(status)
			? CommunicationDeliveryOutcome.Exception
			: CommunicationDeliveryOutcome.Unconfirmed;
	}

	private static void AddDeliveryCounts(CommunicationDeliveryCountsDto counts, CommunicationDeliveryOutcome outcome, int count)
	{
		counts.Attempts += count;
		switch (outcome)
		{
			case CommunicationDeliveryOutcome.Confirmed: counts.Confirmed += count; break;
			case CommunicationDeliveryOutcome.Exception: counts.Exceptions += count; break;
			default: counts.Unconfirmed += count; break;
		}
	}

	private async Task<IQueryable<DeliveryAttempt>> ApplyDeliveryPerformanceFiltersAsync(
		IQueryable<DeliveryAttempt> query, GetDeliveryAttemptListRequestDto input)
	{
		if (input.FromDate.HasValue || input.ToDate.HasValue)
		{
			if (input.FromDate > input.ToDate || input.ToDate == DateOnly.MaxValue)
				throw new AbpValidationException("Choose a valid delivery date range.");

			var zone = await LazyServiceProvider.LazyGetRequiredService<NotificationSchoolTimeZone>().GetAsync();
			if (input.FromDate is { } fromDate)
			{
				var start = DeliveryDayBoundary(fromDate, zone);
				query = query.Where(attempt => attempt.CreationTime >= start);
			}
			if (input.ToDate is { } toDate)
			{
				var end = DeliveryDayBoundary(toDate.AddDays(1), zone);
				query = query.Where(attempt => attempt.CreationTime < end);
			}
		}

		return input.Outcome switch
		{
			null => query,
			CommunicationDeliveryOutcome.Confirmed => query.Where(attempt => Enumerable.Contains(ConfirmedDeliveryStatuses, attempt.Status)),
			CommunicationDeliveryOutcome.Exception => query.Where(attempt => Enumerable.Contains(DeliveryExceptionStatuses, attempt.Status)),
			CommunicationDeliveryOutcome.Unconfirmed => query.Where(attempt => !Enumerable.Contains(ConfirmedDeliveryStatuses, attempt.Status)
				&& !Enumerable.Contains(DeliveryExceptionStatuses, attempt.Status)),
			_ => throw new AbpValidationException("Choose a valid delivery outcome.")
		};
	}
}
