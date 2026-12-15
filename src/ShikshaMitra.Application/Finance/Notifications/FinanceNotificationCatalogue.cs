using System;
using System.Collections.Generic;
using System.Linq;
using ShikshaMitra.Communication;
using ShikshaMitra.Communication.Notifications;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using static ShikshaMitra.Communication.Notifications.FinanceNotificationEventKeys;

namespace ShikshaMitra.Finance.Notifications;

[ExposeServices(typeof(FinanceNotificationCatalogue), typeof(INotificationEventDefinitionProvider))]
public sealed class FinanceNotificationCatalogue : INotificationEventDefinitionProvider, IScopedDependency
{
	private static readonly IReadOnlyList<NotificationEventDefinition> Definitions = Array.AsReadOnly(
		new[]
		{
			Define(ReceiptIssued, "Receipts"), Define(PendingVerification, "Payments"), Define(VerificationRejected, "Payments"),
			Define(DueSoon, "Fees"), Define(Overdue, "Fees")
		}.Concat(FinanceAuditNotificationEvents.All.Select(item =>
			Define(item.Key, item.Category, FinanceAuditNotificationEvents.Source,
				item.StaffOnly ? FinanceAuditNotificationEvents.SelectedStaff : "PrimaryGuardian"))).ToArray());

	public IReadOnlyList<NotificationEventDefinition> GetAll() => Definitions;

	public NotificationEventDefinition Get(string eventKey) => Definitions.SingleOrDefault(x => x.EventKey == eventKey)
		?? throw new BusinessException(NotificationErrorCodes.EventUnknown);

	private static NotificationEventDefinition Define(string eventKey, string category, string? sourceType = null,
		string recipient = "PrimaryGuardian")
	{
		var reminder = IsFeeReminder(eventKey);
		var source = sourceType ?? (reminder ? FeeSource : PaymentSource);
		List<NotificationVariableDefinition> variables =
		[
			new("school_name", NotificationVariableType.Text, true, NotificationVariableSensitivity.Public),
			new("source_link", NotificationVariableType.Link, true, NotificationVariableSensitivity.AuthenticatedLink)
		];
		if (reminder) variables.Add(new("fee_due_date", NotificationVariableType.Date, true, NotificationVariableSensitivity.Personal));
		return new(eventKey, category, source, source, 1, reminder ? NotificationTriggerType.Due : NotificationTriggerType.Change,
			NotificationDeliveryProfile.Private, Array.AsReadOnly(new[] { recipient }),
			Array.AsReadOnly(new[] { CommunicationChannelType.InApp }), variables.AsReadOnly(), []);
	}
}
