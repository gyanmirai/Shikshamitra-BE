using System.Linq;
using ShikshaMitra.Communication;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Transport.Notifications;
using Xunit;

namespace ShikshaMitra.Transport;

public class TransportNotificationCatalogue_Tests
{
	[Theory]
	[InlineData(TransportNotificationEventKeys.Approved, "PrimaryGuardian", "Guardian")]
	[InlineData(TransportNotificationEventKeys.Rejected, "PrimaryGuardian", "Guardian")]
	[InlineData(TransportNotificationEventKeys.DriverAssigned, "AssignedDriver", "AssignedDriver")]
	[InlineData(TransportNotificationEventKeys.MaintenanceRecorded, "AssignedDriver", "AssignedDriver")]
	public void Transport_events_have_an_in_app_recipient_and_starter_message(string eventKey, string selector, string recipient)
	{
		var definition = new TransportNotificationCatalogue().Get(eventKey);
		Assert.Equal(selector, Assert.Single(definition.RecipientSelectors));
		Assert.Equal(CommunicationChannelType.InApp, Assert.Single(definition.SupportedChannels));
		Assert.Equal(NotificationTriggerType.Change, definition.TriggerType);
		Assert.True(NotificationTemplateEventModule.Contains(eventKey, CommunicationSourceModule.Transport));
		Assert.False(NotificationTemplateEventModule.Contains(eventKey, CommunicationSourceModule.Finance));
		var content = new NotificationDefaultTemplateFactory().Create(definition, recipient, CommunicationChannelType.InApp, "en");
		Assert.False(string.IsNullOrWhiteSpace(content.Subject));
		Assert.Contains("{{school_name}}", content.Body);
	}

	[Fact]
	public void Transport_campaign_is_owned_by_the_notification_workflow()
	{
		Assert.Equal("TransportNotification", NotificationCampaignTypes.ForModule(CommunicationSourceModule.Transport));
		Assert.True(NotificationCampaignTypes.IsWorkflowOwned(" transportnotification "));
		Assert.Equal(4, new TransportNotificationCatalogue().GetAll().Select(x => x.EventKey).Distinct().Count());
	}
}
