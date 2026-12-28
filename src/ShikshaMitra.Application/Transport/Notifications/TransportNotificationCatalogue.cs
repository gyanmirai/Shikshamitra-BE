using System.Collections.Generic;
using System.Linq;
using ShikshaMitra.Communication;
using ShikshaMitra.Communication.Notifications;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using static ShikshaMitra.Communication.Notifications.TransportNotificationEventKeys;

namespace ShikshaMitra.Transport.Notifications;

[ExposeServices(typeof(TransportNotificationCatalogue), typeof(INotificationEventDefinitionProvider))]
public sealed class TransportNotificationCatalogue : INotificationEventDefinitionProvider, IScopedDependency
{
	private static readonly IReadOnlyList<NotificationEventDefinition> Definitions =
		[Define(Submitted, "Transport requests"), Define(ReviewRequested, "Transport requests"), Define(Approved, "Transport requests"), Define(Rejected, "Transport requests"),
		 Define(OnHold, "Transport requests"), Define(Cancelled, "Transport requests"),
		 Define(CancellationSubmitted, "Transport requests"), Define(CancellationReviewRequested, "Transport requests"),
		 Define(CancellationApproved, "Transport requests"), Define(CancellationRejected, "Transport requests"),
		 Define(CancellationOnHold, "Transport requests"), Define(CancellationWithdrawn, "Transport requests"),
		 Define(RouteAssigned, "Transport members"), Define(StopChanged, "Transport members"),
		 Define(MembershipActivated, "Transport members"), Define(MembershipEnded, "Transport members"),
		 Define(RouteCreated, "Routes & stops"), Define(RoutePublished, "Routes & stops"),
		 Define(StopCreated, "Routes & stops"), Define(RouteStopAdded, "Routes & stops"),
		 Define(DriverAssigned, "Routes & stops"), Define(ConductorAssigned, "Routes & stops"),
		 Define(StaffAdded, "Transport staff"), Define(VehicleRegistered, "Fleet"),
		 Define(MaintenanceRecorded, "Fleet maintenance"),
		 Define(ComplianceExpiring, "Fleet compliance", NotificationTriggerType.Due),
		 Define(ComplianceExpired, "Fleet compliance", NotificationTriggerType.Due),
		 Define(Boarded, "Transport attendance"), Define(DroppedOff, "Transport attendance"),
		 Define(DidNotRide, "Transport attendance"), Define(AttendanceCorrected, "Transport attendance"), Define(FeeApplied, "Transport fees"),
		 Define(FeeActionRequired, "Transport fees")];

	public IReadOnlyList<NotificationEventDefinition> GetAll() => Definitions;

	public NotificationEventDefinition Get(string eventKey) => Definitions.SingleOrDefault(x => x.EventKey == eventKey)
		?? throw new BusinessException(NotificationErrorCodes.EventUnknown);

	private static NotificationEventDefinition Define(string eventKey, string category, NotificationTriggerType trigger = NotificationTriggerType.Change) =>
		new(eventKey, category, SourceFor(eventKey)!, SourceFor(eventKey)!, 1, trigger,
			NotificationDeliveryProfile.Private, SupportsStudentAccount(eventKey)
				? ["PrimaryGuardian", "StudentAccount"] : [StaffSelector(eventKey) ?? "PrimaryGuardian"], [CommunicationChannelType.InApp],
			Variables(eventKey), []);

	private static IReadOnlyList<NotificationVariableDefinition> Variables(string eventKey) =>
		eventKey is ComplianceExpiring or ComplianceExpired
			? [new("school_name", NotificationVariableType.Text, true, NotificationVariableSensitivity.Public),
				new("source_link", NotificationVariableType.Link, true, NotificationVariableSensitivity.AuthenticatedLink),
				new("certificate_type", NotificationVariableType.Text, true, NotificationVariableSensitivity.Public),
				new("vehicle_number", NotificationVariableType.Text, true, NotificationVariableSensitivity.Public),
				new("expiry_date", NotificationVariableType.Date, true, NotificationVariableSensitivity.Public)]
			: [new("school_name", NotificationVariableType.Text, true, NotificationVariableSensitivity.Public),
				new("source_link", NotificationVariableType.Link, true, NotificationVariableSensitivity.AuthenticatedLink)];
}
