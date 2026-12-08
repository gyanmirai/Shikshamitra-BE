using ShikshaMitra.Communication;
using ShikshaMitra.Communication.Notifications;
using Xunit;

namespace ShikshaMitra.Finance;

public class FinanceNotificationCampaign_Tests
{
	[Theory]
	[InlineData(CommunicationSourceModule.Finance, "FinanceNotification")]
	[InlineData(CommunicationSourceModule.Student, "StudentNotification")]
	[InlineData(CommunicationSourceModule.Academic, "AcademicNotification")]
	public void Workflow_campaign_is_registered_for_its_own_module(CommunicationSourceModule module, string campaign)
	{
		Assert.Equal(campaign, NotificationCampaignTypes.ForModule(module));
		Assert.True(NotificationCampaignTypes.IsWorkflowOwned($" {campaign.ToLowerInvariant()} "));
	}

	[Fact]
	public void Unregistered_module_cannot_fall_through_to_academic()
	{
		Assert.Null(NotificationCampaignTypes.ForModule(CommunicationSourceModule.Manual));
	}
}
