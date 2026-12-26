using System;
using System.Linq;
using ShikshaMitra.Communication;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.HR.AttendanceAndLeaves;

namespace ShikshaMitra.HR.Notifications;

// Project only safe metadata before combining the queues. No payloads, addresses or source IDs.
internal sealed class HrDeliveryHistory
{
	public Guid Id { get; init; }
	public string Source { get; init; } = "";
	public string EventKey { get; init; } = "";
	public string? Channel { get; init; }
	public string Status { get; init; } = "";
	public DateTimeOffset QueuedAt { get; init; }
	public int Attempts { get; init; }
	public string? Recipient { get; init; }
	public string? ErrorCode { get; init; }
	public string? RetryToken { get; init; }

	internal static IQueryable<HrDeliveryHistory> Query(Guid school, string[] keys, DateTimeOffset now,
		IQueryable<NotificationIntent> intents, IQueryable<NotificationDispatch> dispatches, IQueryable<NotificationInfo> attendance)
	{
		var events = intents.Where(i => i.TenantId == school && !i.IsDeleted && i.RuleId.HasValue &&
			i.Origin == NotificationIntentOrigin.Automatic && keys.Contains(i.EventKey));
		var sends = dispatches.Where(d => d.TenantId == school && !d.IsDeleted);

		// An event is represented by its individual deliveries as soon as they exist.
		var waiting = events.Where(i => !sends.Any(d => d.IntentId == i.Id)).Select(i => new HrDeliveryHistory
		{
			Id = i.Id, Source = "event", EventKey = i.EventKey, Channel = null,
			Status = i.Status == NotificationIntentState.Processing ? "processing" :
				i.Status == NotificationIntentState.Ready || i.Status == NotificationIntentState.Scheduled ||
				i.Status == NotificationIntentState.AwaitingDelivery ? "pending" :
				i.Status == NotificationIntentState.NeedsReview || i.Status == NotificationIntentState.PartiallyFailed
					? "failed" : "cancelled",
			QueuedAt = i.OccurredAt, Attempts = 0, Recipient = null, ErrorCode = i.ErrorCode, RetryToken = null
		});
		var deliveries = from d in sends
			join i in events on d.IntentId equals i.Id
			select new HrDeliveryHistory
			{
				Id = d.Id, Source = "dispatch", EventKey = i.EventKey,
				Channel = d.Channel == CommunicationChannelType.InApp ? "inApp" : "email",
				Status = d.Status == NotificationDispatchState.Pending ? "pending" :
					d.Status == NotificationDispatchState.Processing ? "processing" :
					d.Status == NotificationDispatchState.ProviderAccepted ? "accepted" :
					d.Status == NotificationDispatchState.Delivered ? "delivered" :
					d.Status == NotificationDispatchState.Read ? "read" :
					d.Status == NotificationDispatchState.UnknownAcceptance ? "uncertain" :
					d.Status == NotificationDispatchState.Skipped ? "cancelled" : "failed",
				QueuedAt = i.OccurredAt, Attempts = d.AttemptNumber, Recipient = null, ErrorCode = d.ErrorCode,
				RetryToken = d.Status == NotificationDispatchState.Failed && d.Channel == CommunicationChannelType.Email &&
					d.ErrorCode == "SmtpTemporaryRejection" && d.AttemptNumber < NotificationDispatch.MaximumAttempts &&
					d.DeliveryAttemptId.HasValue && d.IoStartedAt.HasValue && d.IoLeaseId.HasValue &&
					!d.AcceptedAt.HasValue && d.ProviderMessageId == null && !d.LeaseId.HasValue &&
					(d.ExpiresAt == null || d.ExpiresAt > now) ? d.ConcurrencyStamp : null
			};
		var mail = attendance.Where(a => a.TenantId == school).Select(a => new HrDeliveryHistory
		{
			Id = a.Id, Source = "attendance",
			EventKey = a.NotificationType == EmployeeAttendanceStatusType.Present ? "Attendance.Present" :
				a.NotificationType == EmployeeAttendanceStatusType.HalfDayLeave ? "Attendance.HalfDay" : "Attendance.Absent",
			Channel = "email",
			Status = a.DeliveryStatus == "PENDING" ? "pending" : a.DeliveryStatus == "PROCESSING" ? "processing" :
				a.DeliveryStatus == "ACCEPTED" ? "accepted" : a.DeliveryStatus == "CANCELLED" ? "cancelled" :
				a.DeliveryStatus == "UNCERTAIN" ? "uncertain" : "failed",
			QueuedAt = a.NotificationTime, Attempts = a.Attempts, Recipient = a.ReceiverName, ErrorCode = null,
			RetryToken = a.DeliveryStatus == "FAILED" && a.Attempts >= 1 && a.Attempts <= 3 &&
				a.RuleId.HasValue && a.EmployeeId.HasValue && a.AttendanceDate.HasValue && !a.IsDelivered
				? a.ConcurrencyStamp : null
		});
		return waiting.Concat(deliveries).Concat(mail);
	}

	internal HrDeliveryRow ToRow(bool enabled) => new(Id, Source, EventKey, Channel, Status,
		QueuedAt, Attempts, Guidance(), Recipient, enabled ? RetryToken : null);

	private string Guidance() => Status switch
	{
		"uncertain" => "Check provider records before contacting the employee. Another send could duplicate this email.",
		"accepted" => "The provider accepted the email. Mailbox receipt is unconfirmed.",
		"delivered" => Channel == "inApp" ? "Delivered to the inbox." : "Delivery confirmed.",
		"read" => "Marked as read.",
		"processing" => "A worker has claimed this item. Refresh to check the result.",
		"pending" when Attempts > 0 => "A retry is scheduled. No action is needed.",
		"pending" => "Waiting for the next eligible processing time.",
		_ when ErrorCode == NotificationErrorCodes.ProviderUnavailable => "Check the school email provider settings.",
		_ when ErrorCode == NotificationErrorCodes.RecipientIneligible => "The recipient no longer qualifies for this notice.",
		_ when ErrorCode == "SourceExpired" => "The original event has expired.",
		"cancelled" => "No send was needed. Check the rule, current record and recipient eligibility.",
		"failed" when Source == "attendance" || ErrorCode == "SmtpTemporaryRejection" =>
			"Email was rejected. Check the school sender and employee login before retrying.",
		_ => "Check the event rule, recipient access and delivery settings."
	};
}
