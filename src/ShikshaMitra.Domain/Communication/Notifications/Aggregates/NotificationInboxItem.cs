using System;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Auditing;

namespace ShikshaMitra.Communication.Notifications;

[DisableAuditing]
public class NotificationInboxItem : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
	public const string AnnouncementSource = "Communication.Announcement";
	public const string SchoolScheduleSource = "Academic.SchoolSchedule";
	public const string AppointmentSource = "Communication.Appointment";
	public const string SuggestionFeedbackSource = "Communication.SuggestionFeedback";
	public const string TransportRequestMessageSource = "Transport.RequestMessage";
	public const int MaximumBodyLength = 4000;
	public const int MaximumLinkLength = 1000;
	public Guid? TenantId { get; private set; }
	public Guid UserId { get; private set; }
	public Guid? DispatchId { get; private set; }
	public Guid? StudentId { get; private set; }
	public string SourceType { get; private set; } = string.Empty;
	public Guid SourceId { get; private set; }
	public string ContextKey { get; private set; } = string.Empty;
	public string LogicalKey { get; private set; } = string.Empty;
	public string Title { get; private set; } = string.Empty;
	public string Body { get; private set; } = string.Empty;
	public string RelativeLink { get; private set; } = string.Empty;
	public DateTimeOffset? ReadAt { get; private set; }
	public DateTimeOffset? AcknowledgedAt { get; private set; }
	protected NotificationInboxItem() { }

	public void MarkRead(DateTimeOffset at) => ReadAt ??= at.ToUniversalTime();
	public void Acknowledge(DateTimeOffset at)
	{
		AcknowledgedAt ??= at.ToUniversalTime();
		MarkRead(AcknowledgedAt.Value);
	}

	public NotificationInboxItem(Guid id, Guid tenantId, Guid userId, Guid dispatchId, string sourceType,
		Guid sourceId, string contextKey, string logicalKey, string title, string body, string relativeLink,
		Guid? studentId = null)
		: this(id, tenantId, userId, (Guid?)NotificationDataGuard.Identifier(dispatchId, nameof(dispatchId)),
			sourceType, sourceId, contextKey, logicalKey, title, body, relativeLink, studentId)
	{
	}

	public static NotificationInboxItem ForAnnouncement(Guid id, Guid tenantId, Guid userId, Guid campaignId,
		string title, string body, Guid? studentId, string? accountType) =>
		new(id, tenantId, userId, (Guid?)null, AnnouncementSource, campaignId, accountType ?? "user",
			$"announcement:{campaignId:N}", title, body, string.Empty, studentId);

	public static NotificationInboxItem ForSchoolSchedule(Guid id, Guid tenantId, Guid userId, Guid scheduleId, string revision,
		string title, string body, string relativeLink, Guid? studentId, string? accountType) =>
		new(id, tenantId, userId, (Guid?)null, SchoolScheduleSource, scheduleId, accountType ?? "user",
			$"school-schedule:{revision}", title, body, relativeLink, studentId);

	public static NotificationInboxItem ForAppointment(Guid id, Guid tenantId, Guid userId, Guid studentId,
		Guid appointmentId, string title, string body, string relativeLink) =>
		new(id, tenantId, userId, (Guid?)null, AppointmentSource, appointmentId, "guardian",
			$"appointment-decision:{appointmentId:N}", title, body, relativeLink, studentId);

	public static NotificationInboxItem ForSuggestionFeedback(Guid id, Guid tenantId, Guid userId,
		Guid suggestionId, string title, string body) =>
		new(id, tenantId, userId, (Guid?)null, SuggestionFeedbackSource, suggestionId, "user",
			$"suggestion-feedback:{suggestionId:N}", title, body, string.Empty, null);

	public static NotificationInboxItem ForTransportRequestMessage(Guid id, Guid tenantId, Guid userId, Guid studentId,
		Guid messageId, string accountType, string relativeLink) =>
		new(id, tenantId, userId, (Guid?)null, TransportRequestMessageSource, messageId, accountType,
			$"transport-message:{messageId:N}", "Transport request update", "A message was sent about your transport request.", relativeLink, studentId);

	private NotificationInboxItem(Guid id, Guid tenantId, Guid userId, Guid? dispatchId, string sourceType,
		Guid sourceId, string contextKey, string logicalKey, string title, string body, string relativeLink,
		Guid? studentId) : base(id)
	{
		TenantId = NotificationDataGuard.Identifier(tenantId, nameof(tenantId));
		UserId = NotificationDataGuard.Identifier(userId, nameof(userId));
		DispatchId = dispatchId;
		SourceType = NotificationDataGuard.Text(sourceType, nameof(sourceType), 80);
		SourceId = NotificationDataGuard.Identifier(sourceId, nameof(sourceId));
		ContextKey = NotificationDataGuard.Text(contextKey, nameof(contextKey), 192);
		LogicalKey = NotificationDataGuard.Text(logicalKey, nameof(logicalKey), 128);
		Title = NotificationDataGuard.Text(title, nameof(title), 256);
		Body = NotificationDataGuard.Text(body, nameof(body), MaximumBodyLength);
		RelativeLink = NotificationDataGuard.Text(relativeLink, nameof(relativeLink), MaximumLinkLength,
			allowEmpty: !dispatchId.HasValue);
		StudentId = studentId;
	}
}
