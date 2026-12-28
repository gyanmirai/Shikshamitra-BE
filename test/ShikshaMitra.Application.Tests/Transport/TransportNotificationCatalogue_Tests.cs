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
	[InlineData(TransportNotificationEventKeys.Submitted, "PrimaryGuardian", "Guardian")]
	[InlineData(TransportNotificationEventKeys.ReviewRequested, "TransportOffice", "TransportOffice")]
	[InlineData(TransportNotificationEventKeys.AttendanceCorrected, "PrimaryGuardian", "Guardian")]
	[InlineData(TransportNotificationEventKeys.OnHold, "PrimaryGuardian", "Guardian")]
	[InlineData(TransportNotificationEventKeys.Cancelled, "PrimaryGuardian", "Guardian")]
	[InlineData(TransportNotificationEventKeys.CancellationSubmitted, "PrimaryGuardian", "Guardian")]
	[InlineData(TransportNotificationEventKeys.CancellationReviewRequested, "TransportOffice", "TransportOffice")]
	[InlineData(TransportNotificationEventKeys.CancellationApproved, "PrimaryGuardian", "Guardian")]
	[InlineData(TransportNotificationEventKeys.CancellationRejected, "PrimaryGuardian", "Guardian")]
	[InlineData(TransportNotificationEventKeys.CancellationOnHold, "PrimaryGuardian", "Guardian")]
	[InlineData(TransportNotificationEventKeys.CancellationWithdrawn, "PrimaryGuardian", "Guardian")]
	[InlineData(TransportNotificationEventKeys.RouteAssigned, "PrimaryGuardian", "Guardian")]
	[InlineData(TransportNotificationEventKeys.StopChanged, "PrimaryGuardian", "Guardian")]
	[InlineData(TransportNotificationEventKeys.MembershipActivated, "PrimaryGuardian", "Guardian")]
	[InlineData(TransportNotificationEventKeys.MembershipEnded, "PrimaryGuardian", "Guardian")]
	[InlineData(TransportNotificationEventKeys.RouteCreated, "TransportOffice", "TransportOffice")]
	[InlineData(TransportNotificationEventKeys.RoutePublished, "TransportOffice", "TransportOffice")]
	[InlineData(TransportNotificationEventKeys.StopCreated, "TransportOffice", "TransportOffice")]
	[InlineData(TransportNotificationEventKeys.RouteStopAdded, "AssignedDriver", "AssignedDriver")]
	[InlineData(TransportNotificationEventKeys.ConductorAssigned, "AssignedConductor", "AssignedConductor")]
	[InlineData(TransportNotificationEventKeys.StaffAdded, "TransportStaff", "TransportStaff")]
	[InlineData(TransportNotificationEventKeys.VehicleRegistered, "TransportOffice", "TransportOffice")]
	[InlineData(TransportNotificationEventKeys.ComplianceExpiring, "TransportOffice", "TransportOffice")]
	[InlineData(TransportNotificationEventKeys.ComplianceExpired, "TransportOffice", "TransportOffice")]
	[InlineData(TransportNotificationEventKeys.Boarded, "PrimaryGuardian", "Guardian")]
	[InlineData(TransportNotificationEventKeys.DroppedOff, "PrimaryGuardian", "Guardian")]
	[InlineData(TransportNotificationEventKeys.DidNotRide, "PrimaryGuardian", "Guardian")]
	[InlineData(TransportNotificationEventKeys.FeeApplied, "PrimaryGuardian", "Guardian")]
	[InlineData(TransportNotificationEventKeys.FeeActionRequired, "TransportOffice", "TransportOffice")]
	public void Transport_events_have_an_in_app_recipient_and_starter_message(string eventKey, string selector, string recipient)
	{
		var definition = new TransportNotificationCatalogue().Get(eventKey);
		Assert.Contains(selector, definition.RecipientSelectors);
		var studentEligible = TransportNotificationEventKeys.SourceFor(eventKey) is TransportNotificationEventKeys.Source or
			TransportNotificationEventKeys.MemberSource or TransportNotificationEventKeys.AttendanceSource;
		Assert.Equal(studentEligible, definition.RecipientSelectors.Contains("StudentAccount"));
		Assert.Equal(studentEligible ? 2 : 1, definition.RecipientSelectors.Count);
		Assert.Equal(CommunicationChannelType.InApp, Assert.Single(definition.SupportedChannels));
		Assert.Equal(eventKey is TransportNotificationEventKeys.ComplianceExpiring or TransportNotificationEventKeys.ComplianceExpired
			? NotificationTriggerType.Due : NotificationTriggerType.Change, definition.TriggerType);
		Assert.Equal(TransportNotificationEventKeys.SourceFor(eventKey), definition.SourceType);
		Assert.True(NotificationTemplateEventModule.Contains(eventKey, CommunicationSourceModule.Transport));
		Assert.False(NotificationTemplateEventModule.Contains(eventKey, CommunicationSourceModule.Finance));
		var content = new NotificationDefaultTemplateFactory().Create(definition, recipient, CommunicationChannelType.InApp, "en");
		Assert.False(string.IsNullOrWhiteSpace(content.Subject));
		Assert.Contains("{{school_name}}", content.Body);
		if (studentEligible)
		{
			var studentContent = new NotificationDefaultTemplateFactory().Create(definition, "StudentAccount", CommunicationChannelType.InApp, "en");
			Assert.False(string.IsNullOrWhiteSpace(studentContent.Subject));
		}
	}

	[Fact]
	public void Transport_campaign_is_owned_by_the_notification_workflow()
	{
		Assert.Equal("TransportNotification", NotificationCampaignTypes.ForModule(CommunicationSourceModule.Transport));
		Assert.True(NotificationCampaignTypes.IsWorkflowOwned(" transportnotification "));
		Assert.Equal(33, new TransportNotificationCatalogue().GetAll().Select(x => x.EventKey).Distinct().Count());
	}
}
