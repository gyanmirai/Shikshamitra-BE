using System;
using Shouldly;
using Xunit;

namespace ShikshaMitra.Communication;

public class AnnouncementLifecycle_Tests
{
	[Fact]
	public void Delivered_Announcement_Completes_At_Its_Due_Time()
	{
		var dueAt = new DateTimeOffset(2030, 4, 3, 9, 0, 0, TimeSpan.Zero);
		var announcement = new CommunicationCampaign(Guid.NewGuid(), Guid.NewGuid())
		{
			CampaignType = "Announcement",
			Status = CommunicationCampaignStatus.Sent,
			DueAt = dueAt
		};

		announcement.GetAnnouncementStatus(dueAt.AddTicks(-1)).ShouldBe("Delivered");
		announcement.GetAnnouncementStatus(dueAt).ShouldBe("Completed");
	}

	[Fact]
	public void Legacy_Delivered_Announcement_Without_Due_Time_Remains_Delivered()
	{
		var announcement = new CommunicationCampaign(Guid.NewGuid(), Guid.NewGuid())
		{
			CampaignType = "Announcement",
			Status = CommunicationCampaignStatus.Sent
		};

		announcement.GetAnnouncementStatus(DateTimeOffset.UtcNow).ShouldBe("Delivered");
	}

	[Fact]
	public void Undelivered_Announcement_Completes_At_Due_Time()
	{
		var now = DateTimeOffset.UtcNow;
		var announcement = new CommunicationCampaign(Guid.NewGuid(), Guid.NewGuid())
		{
			CampaignType = "Announcement", Status = CommunicationCampaignStatus.Scheduled,
			ScheduledAt = now.AddMinutes(-5), DueAt = now
		};
		announcement.GetAnnouncementStatus(now.AddMinutes(-6)).ShouldBe("Scheduled");
		announcement.GetAnnouncementStatus(now.AddMinutes(-5)).ShouldBe("Delivered");
		announcement.GetAnnouncementStatus(now).ShouldBe("Completed");
	}

	[Fact]
	public void Queued_Email_After_Publication_Is_Delivered_Even_Before_The_Outcome_Is_Known()
	{
		var now = DateTimeOffset.UtcNow;
		var announcement = new CommunicationCampaign(Guid.NewGuid(), Guid.NewGuid())
		{
			CampaignType = "Announcement", Status = CommunicationCampaignStatus.Queued,
			PublishedAt = now, DueAt = now.AddMinutes(5), QueuedCount = 1
		};
		announcement.GetAnnouncementStatus(now).ShouldBe("Delivered");
		announcement.GetAnnouncementStatus(now.AddMinutes(5)).ShouldBe("Completed");
		announcement.GetAnnouncementStatus(now, hasSentAttempt: true).ShouldBe("Delivered");
	}

	[Fact]
	public void First_InApp_Delivery_Changes_Announcement_Status_While_Emails_Remain_Queued()
	{
		var now = DateTimeOffset.UtcNow;
		var announcement = new CommunicationCampaign(Guid.NewGuid(), Guid.NewGuid())
		{
			CampaignType = "Announcement", Status = CommunicationCampaignStatus.Queued,
			PublishedAt = now, DueAt = now.AddHours(1), QueuedCount = 19, DeliveredCount = 1
		};

		announcement.GetAnnouncementStatus(now).ShouldBe("Delivered");
		announcement.QueuedCount.ShouldBe(19);
		announcement.GetAnnouncementStatus(now.AddHours(1)).ShouldBe("Completed");
	}
}
