using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Communication;

namespace ShikshaMitra.Application.Communication;

public partial class CommunicationAppService
{
	private async Task<IQueryable<DeliveryAttempt>> GetSentCommunicationAttemptsAsync()
	{
		var tenantId = CurrentTenant.Id;
		return (await _deliveryAttemptRepository.GetQueryableAsync())
			.Where(attempt => attempt.TenantId == tenantId &&
				(attempt.Status == CommunicationDeliveryStatus.Sent || attempt.Status == CommunicationDeliveryStatus.Delivered ||
				attempt.Status == CommunicationDeliveryStatus.Read || attempt.Status == CommunicationDeliveryStatus.Replied ||
				attempt.Status == CommunicationDeliveryStatus.Acknowledged));
	}

	private async Task<HashSet<Guid>> FindPartiallySentAnnouncementIdsAsync(IReadOnlyList<CommunicationCampaign> campaigns)
	{
		// One confirmed delivery is enough to classify a published announcement as delivered.
		var ids = campaigns.Where(campaign => IsAnnouncementCampaign(campaign.CampaignType) &&
			!campaign.IsDeleted && campaign.Status is (CommunicationCampaignStatus.PartiallyFailed or
				CommunicationCampaignStatus.Queued or CommunicationCampaignStatus.Sending or CommunicationCampaignStatus.Failed) &&
			campaign.PublishedAt.HasValue && campaign.DeliveredCount == 0)
			.Select(campaign => campaign.Id).ToArray();
		if (ids.Length == 0) return [];

		var sentAttempts = await GetSentCommunicationAttemptsAsync();
		var sentIds = await AsyncExecuter.ToListAsync(sentAttempts
			.Where(attempt => Enumerable.Contains(ids, attempt.CampaignId))
			.Select(attempt => attempt.CampaignId).Distinct());
		return sentIds.ToHashSet();
	}

	private static AnnouncementWorklistResult FilterAnnouncementWorklist(
		List<CommunicationCampaignDto> rows, AnnouncementWorklistRequest input, CommunicationColumnFilter[][] filters)
	{
		var zone = SchoolScheduleRecurrence.GetZone("Asia/Kolkata");
		var matching = rows.Where(row => filters.All(group => group.Any(filter => filter.Column switch
		{
			"title" => filter.Text(row.Title),
			"type" => filter.Text(row.AnnouncementTypeId.HasValue ? row.AnnouncementTypeName ?? "Announcement" : null),
			"audience" => row.AudienceDefinition.GroupIds.Any(id =>
					filter.Text(row.GroupNames.GetValueOrDefault(id, "Unavailable group"))) ||
				(row.AudienceDefinition.StudentIds.Count > 0 && filter.Text("Student")) ||
				(row.AudienceDefinition.AutoGroup is not null && filter.Text("Auto group")),
			"startDate" => filter.Date(row.ScheduledAt, zone),
			"endDate" => filter.Date(row.DueAt, zone),
			"createdBy" => filter.Text(row.CreatorName),
			"createdOn" => filter.Date(new DateTimeOffset(DateTime.SpecifyKind(row.CreationTime, DateTimeKind.Utc)), zone),
			"status" => filter.Text(row.AnnouncementStatus),
			_ => false
		}))).ToList();
		var counts = matching.GroupBy(row => row.AnnouncementStatus!)
			.ToDictionary(group => group.Key, group => group.Count());
		counts["All"] = matching.Count - counts.GetValueOrDefault("Deleted");
		var status = string.IsNullOrEmpty(input.Status) ? "All" : input.Status;
		var page = matching.Where(row => status == "All" ? row.AnnouncementStatus != "Deleted" : row.AnnouncementStatus == status)
			.Skip(input.SkipCount).Take(input.MaxResultCount).ToList();
		return new AnnouncementWorklistResult(page, counts.GetValueOrDefault(status), counts);
	}
}
