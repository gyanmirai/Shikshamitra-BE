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
}
