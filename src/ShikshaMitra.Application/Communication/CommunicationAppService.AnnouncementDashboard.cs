using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Communication;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Security.UserScope;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;

namespace ShikshaMitra.Application.Communication;

public partial class CommunicationAppService
{
	public async Task<AnnouncementDashboardDto> GetAnnouncementDashboardAsync(Guid academicYearId,
		DateOnly? fromDate = null, DateOnly? toDate = null)
	{
		await CheckPolicyAsync(ShikshaMitraSubmodulePermissions.Communication.Dashboard.View);
		await CheckPolicyAsync(ShikshaMitraSubmodulePermissions.Communication.Announcements.View);
		using var snapshot = UnitOfWorkManager.Begin(new AbpUnitOfWorkOptions
		{
			IsTransactional = true,
			IsolationLevel = IsolationLevel.Serializable
		}, requiresNew: true);
		var scope = await RequireCampaignAcademicYearAsync(academicYearId);
		var zone = await LazyServiceProvider.LazyGetRequiredService<NotificationSchoolTimeZone>().GetAsync();
		var now = DateTimeOffset.UtcNow;
		var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
		var (firstDay, lastDay) = ResolveDashboardActivityRange(today, fromDate, toDate);
		var totalDays = lastDay.DayNumber - firstDay.DayNumber + 1;
		var boundaries = Enumerable.Range(0, totalDays + 1)
			.Select(index => new DateTimeOffset(DeliveryDayBoundary(firstDay.AddDays(index), zone))).ToArray();
		var start = boundaries[0];
		var end = boundaries[^1];
		var todayStart = new DateTimeOffset(DeliveryDayBoundary(today, zone));
		var tomorrowStart = new DateTimeOffset(DeliveryDayBoundary(today.AddDays(1), zone));

		// Match announcement-worklist lifecycle classification. Restrict candidates before evaluating scoped audiences.
		var candidates = await ApplyFamilyCampaignScopeAsync((await _campaignRepository.GetQueryableAsync())
			.Where(campaign => campaign.TenantId == CurrentTenant.Id && campaign.AcademicYearId == academicYearId &&
				campaign.CampaignType == "Announcement" && !campaign.IsDeleted && campaign.Status != CommunicationCampaignStatus.Cancelled));
		var terminalStatuses = new[] { CommunicationCampaignStatus.Sent, CommunicationCampaignStatus.Failed,
			CommunicationCampaignStatus.PartiallyFailed };
		var scheduledStatuses = new[] { CommunicationCampaignStatus.Scheduled, CommunicationCampaignStatus.Queued,
			CommunicationCampaignStatus.Sending };
		var relevant = candidates.Where(campaign =>
			campaign.PublishedAt <= now && (campaign.PublishedAt >= start && campaign.PublishedAt < end ||
				campaign.PublishedAt >= todayStart && campaign.PublishedAt < tomorrowStart) ||
			!campaign.PublishedAt.HasValue && campaign.DeliveredCount == 0 &&
			!Enumerable.Contains(terminalStatuses, campaign.Status) &&
			(!Enumerable.Contains(scheduledStatuses, campaign.Status) ||
				campaign.ScheduledAt > now && campaign.ScheduledAt >= todayStart && campaign.ScheduledAt < tomorrowStart));
		var readOnly = new HashSet<Guid>();
		if (scope?.HasAcademicYearWideScope(academicYearId) != true)
			relevant = await FilterAnnouncementScopeAsync(relevant, readOnly);

		var published = relevant.Where(campaign => campaign.PublishedAt >= start && campaign.PublishedAt < end && campaign.PublishedAt <= now);
		var counts = new int[totalDays];
		foreach (var (offset, windowStart, day1, day2, day3, day4, day5, day6, windowEnd) in DashboardActivityWindows(boundaries))
		{
			var rows = await AsyncExecuter.ToListAsync(published
				.Where(campaign => campaign.PublishedAt >= windowStart && campaign.PublishedAt < windowEnd)
				.GroupBy(campaign => campaign.PublishedAt < day1 ? 0
					: campaign.PublishedAt < day2 ? 1 : campaign.PublishedAt < day3 ? 2 : campaign.PublishedAt < day4 ? 3
					: campaign.PublishedAt < day5 ? 4 : campaign.PublishedAt < day6 ? 5 : 6)
				.Select(group => new { Day = group.Key, Count = group.Count() }));
			foreach (var row in rows)
				counts[offset + row.Day] = row.Count;
		}
		var daily = Enumerable.Range(0, totalDays).Select(index =>
			new AnnouncementDashboardDayDto(firstDay.AddDays(index), counts[index])).ToList();
		var publishedToday = today >= firstDay && today <= lastDay
			? counts[today.DayNumber - firstDay.DayNumber]
			: await AsyncExecuter.CountAsync(relevant.Where(campaign => campaign.PublishedAt >= todayStart &&
				campaign.PublishedAt < tomorrowStart && campaign.PublishedAt <= now));
		var draftCount = await AsyncExecuter.CountAsync(relevant.Where(campaign =>
			!campaign.PublishedAt.HasValue && campaign.DeliveredCount == 0 &&
			!Enumerable.Contains(terminalStatuses, campaign.Status) && !Enumerable.Contains(scheduledStatuses, campaign.Status)));
		var scheduledToday = await AsyncExecuter.CountAsync(relevant.Where(campaign =>
			!campaign.PublishedAt.HasValue && campaign.DeliveredCount == 0 && Enumerable.Contains(scheduledStatuses, campaign.Status) &&
			campaign.ScheduledAt > now && campaign.ScheduledAt >= todayStart && campaign.ScheduledAt < tomorrowStart));
		var recent = await AsyncExecuter.ToListAsync(published.OrderByDescending(campaign => campaign.PublishedAt)
			.ThenBy(campaign => campaign.Id).Take(5).Select(campaign => new AnnouncementDashboardRecentDto(
				campaign.Id, campaign.Title, campaign.PublishedAt, campaign.DueAt <= now ? "Completed" : "Delivered")));

		// Receipt totals cover only fully accessible announcements, grouped by notice and personal account.
		var sharedIds = readOnly.ToArray();
		var receiptCampaigns = published.Where(campaign => !Enumerable.Contains(sharedIds, campaign.Id));
		AnnouncementDashboardReceiptsDto? receipts = null;
		if (daily.All(day => day.Count == 0))
			receipts = new AnnouncementDashboardReceiptsDto(0, 0, 0);
		else if (sharedIds.Length == 0 || await AsyncExecuter.AnyAsync(receiptCampaigns))
		{
			var campaignIds = receiptCampaigns.Select(campaign => campaign.Id);
			var inbox = LazyServiceProvider.LazyGetRequiredService<IRepository<NotificationInboxItem, Guid>>();
			var eligible = (await inbox.GetQueryableAsync()).Where(item => item.TenantId == CurrentTenant.Id &&
				item.SourceType == NotificationInboxItem.AnnouncementSource && campaignIds.Contains(item.SourceId));
			var sent = await AsyncExecuter.CountAsync(eligible.Select(item => new { item.SourceId, item.UserId }).Distinct());
			var read = await AsyncExecuter.CountAsync(eligible.Where(item => item.ReadAt.HasValue)
				.Select(item => new { item.SourceId, item.UserId }).Distinct());
			var acknowledged = await AsyncExecuter.CountAsync(eligible.Where(item => item.AcknowledgedAt.HasValue)
				.Select(item => new { item.SourceId, item.UserId }).Distinct());
			receipts = new AnnouncementDashboardReceiptsDto(sent, read, acknowledged);
		}

		await snapshot.CompleteAsync();
		return new AnnouncementDashboardDto(firstDay, lastDay,
			TimeZoneInfo.TryConvertWindowsIdToIanaId(zone.Id, out var ianaZone) ? ianaZone : zone.Id, now,
			publishedToday, scheduledToday, draftCount, daily, receipts, recent);
	}
}
