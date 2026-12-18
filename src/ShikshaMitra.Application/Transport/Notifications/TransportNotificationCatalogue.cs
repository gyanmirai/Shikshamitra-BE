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
		[Define(Approved, "Transport requests", Source, "PrimaryGuardian"),
		 Define(Rejected, "Transport requests", Source, "PrimaryGuardian"),
		 Define(DriverAssigned, "Routes & stops", AssignmentSource, Driver),
		 Define(MaintenanceRecorded, "Fleet maintenance", MaintenanceSource, Driver)];

	public IReadOnlyList<NotificationEventDefinition> GetAll() => Definitions;

	public NotificationEventDefinition Get(string eventKey) => Definitions.SingleOrDefault(x => x.EventKey == eventKey)
		?? throw new BusinessException(NotificationErrorCodes.EventUnknown);

	private static NotificationEventDefinition Define(string eventKey, string category, string source, string recipient) =>
		new(eventKey, category, source, source, 1, NotificationTriggerType.Change,
			NotificationDeliveryProfile.Private, [recipient], [CommunicationChannelType.InApp],
			[new("school_name", NotificationVariableType.Text, true, NotificationVariableSensitivity.Public),
			 new("source_link", NotificationVariableType.Link, true, NotificationVariableSensitivity.AuthenticatedLink)], []);
}
