using System.Collections.Generic;
using System.Linq;
using ShikshaMitra.Communication;
using ShikshaMitra.Communication.Notifications;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using static ShikshaMitra.Communication.Notifications.HrNotificationEventKeys;

namespace ShikshaMitra.HR.Notifications;

[ExposeServices(typeof(HrNotificationCatalogue), typeof(INotificationEventDefinitionProvider))]
public sealed class HrNotificationCatalogue : INotificationEventDefinitionProvider, IScopedDependency
{
	internal const string StaffName = "staff_name";
	internal const string LeaveDates = "leave_dates";
	internal const string LeaveStart = "leave_start";
	internal const string PayrollMonth = "payroll_month";

	private static readonly IReadOnlyList<NotificationEventDefinition> Definitions =
		[Define(LeaveSubmitted, "Leave", [StaffName, LeaveDates]),
		 Define(LeaveApproved, "Leave", [LeaveDates]),
		 Define(LeaveRejected, "Leave", [LeaveDates]),
		 Define(LeaveCancelled, "Leave", [LeaveDates]),
		 Define(LeavePendingReminder, "Leave", [StaffName, LeaveDates], NotificationTriggerType.Due),
		 Define(LeaveCreditReviewRequested, "Leave", [StaffName, LeaveStart]),
		 Define(LeaveCreditApproved, "Leave", [LeaveStart]),
		 Define(LeaveCreditDeclined, "Leave", [LeaveStart]),
		 Define(PayrollApprovalRequested, "Payroll", [PayrollMonth]),
		 Define(PayrollApproved, "Payroll", [PayrollMonth]),
		 Define(PayrollReturned, "Payroll", [PayrollMonth]),
		 Define(PayslipIssued, "Payslips", [PayrollMonth]),
		 Define(PayslipCorrected, "Payslips", [PayrollMonth]),
		 Define(PayslipCorrectionApprovalRequested, "Payslips", [StaffName, PayrollMonth]),
		 Define(ExitCorrectionRequested, "Staff records", [StaffName]),
		 Define(ExitCorrectionDecided, "Staff records", [StaffName]),
		 Define(OnboardingSubmitted, "Staff records", [StaffName]),
		 Define(AppraisalPublished, "Appraisals", [])];

	public IReadOnlyList<NotificationEventDefinition> GetAll() => Definitions;

	public NotificationEventDefinition Get(string eventKey) => Definitions.SingleOrDefault(x => x.EventKey == eventKey)
		?? throw new BusinessException(NotificationErrorCodes.EventUnknown);

	private static NotificationEventDefinition Define(string eventKey, string category, string[] variables,
		NotificationTriggerType trigger = NotificationTriggerType.Change) =>
		new(eventKey, category, SourceFor(eventKey)!, SourceFor(eventKey)!, 1, trigger,
			NotificationDeliveryProfile.Private, [SelectorFor(eventKey)!],
			SupportsEmail(eventKey) ? [CommunicationChannelType.InApp, CommunicationChannelType.Email] : [CommunicationChannelType.InApp],
			[new("school_name", NotificationVariableType.Text, true, NotificationVariableSensitivity.Public),
			 new("source_link", NotificationVariableType.Link, true, NotificationVariableSensitivity.AuthenticatedLink),
			 new("recipient_name", NotificationVariableType.Text, false, NotificationVariableSensitivity.Personal),
			 .. variables.Select(name => new NotificationVariableDefinition(name, NotificationVariableType.Text, true,
				name == PayrollMonth ? NotificationVariableSensitivity.Public : NotificationVariableSensitivity.Personal))], []);
}
