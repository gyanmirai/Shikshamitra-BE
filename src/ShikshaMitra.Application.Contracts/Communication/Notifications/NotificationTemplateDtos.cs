using System;
using Volo.Abp;
using Volo.Abp.Application.Dtos;

namespace ShikshaMitra.Communication.Notifications;

public enum NotificationTemplateAction { Read, Write, Delete }

public static class NotificationTemplateEventModule
{
	public static bool Contains(string? eventKey, CommunicationSourceModule module) => module switch
	{
		CommunicationSourceModule.Academic => eventKey?.StartsWith("Academic.", StringComparison.Ordinal) == true,
		CommunicationSourceModule.Student => eventKey != null && (eventKey.StartsWith("Student.Attendance.", StringComparison.Ordinal) ||
			StudentNotificationEventKeys.IsLifecycleEvent(eventKey)),
		CommunicationSourceModule.Finance => FinanceNotificationEventKeys.Contains(eventKey),
		CommunicationSourceModule.Transport => TransportNotificationEventKeys.Contains(eventKey),
		CommunicationSourceModule.HR => HrNotificationEventKeys.Contains(eventKey),
		_ => false
	};

	public static void Ensure(string eventKey, CommunicationSourceModule module)
	{
		if (!Contains(eventKey, module)) throw new BusinessException(NotificationErrorCodes.EventUnknown);
	}
}

public sealed record CreateNotificationTemplateDto(string EventKey, string RecipientKind,
	CommunicationChannelType Channel, string LanguageCode, string TemplateName, string Subject, string Body,
	Guid? AcademicMediumId = null, Guid? ExistingTemplateId = null, string? HeaderConcurrencyStamp = null);
public sealed record UpdateNotificationTemplateDraftDto(Guid RevisionId, string Subject, string Body, string ConcurrencyStamp);
public sealed record NotificationTemplateRevisionCommandDto(Guid RevisionId, string ConcurrencyStamp);
public sealed record RestoreNotificationTemplateDto(string HeaderConcurrencyStamp);

public sealed class GetNotificationTemplateListInput : PagedResultRequestDto
{
	public string EventKey { get; set; } = string.Empty;
	public Guid? AcademicMediumId { get; set; }
	public string? Search { get; set; }
}

public sealed record NotificationTemplateDto(Guid TemplateId, Guid RevisionId, int Revision, string TemplateName,
	string EventKey, string RecipientKind, CommunicationChannelType Channel, string LanguageCode,
	string Subject, string Body, int SchemaVersion, string ContentHash, bool IsPublished, bool IsRetired,
	bool IsCurrent, string ConcurrencyStamp, string HeaderConcurrencyStamp, Guid? AcademicMediumId,
	DateTimeOffset? PublishedAt, Guid? PublishedByUserId, bool IsDeleted = false);

public sealed record NotificationTemplatePreviewDto(bool IsSynthetic, NotificationRenderResult Rendered);
public sealed record PreviewNotificationTemplateDraftDto(string EventKey, string RecipientKind,
	CommunicationChannelType Channel, string LanguageCode, string Subject, string Body, Guid? AcademicMediumId = null);

public sealed record PublishedNotificationTemplateOptionDto(Guid TemplateId, Guid RevisionId, string TemplateName,
	string RecipientKind, CommunicationChannelType Channel, string LanguageCode, Guid? AcademicMediumId);
