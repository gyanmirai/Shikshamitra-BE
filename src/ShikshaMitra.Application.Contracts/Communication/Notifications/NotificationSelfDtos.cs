using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Common.Files;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.Communication.Notifications;

public sealed class GetNotificationInboxInput : PagedResultRequestDto
{
	public bool UnreadOnly { get; set; }
	public bool PrioritizeActions { get; set; }
	public string? Category { get; set; }
	public bool ExcludeAcknowledgedAnnouncements { get; set; }
}
public sealed record NotificationInboxItemDto(Guid Id, string Title, string Body, string? RelativeLink,
	DateTime CreationTime, DateTimeOffset? ReadAt, DateTimeOffset? AcknowledgedAt,
	bool RequiresReview = false, bool RequiresAcknowledgement = false)
{
	public string? Category { get; init; }
	public string? AnnouncementPriority { get; init; }
	public string? SourceType { get; init; }
	public Guid? SourceId { get; init; }
	public Guid? StudentId { get; init; }
	public string? EventKey { get; init; }
	public DateOnly? SchoolDate { get; init; }
	public bool HasAnnouncementDocuments { get; init; }
}

public sealed record AnnouncementNotificationDocumentDto(int Index, string Name, string? ContentType, long? SizeInBytes);

public sealed record StudentNotificationRecordDto(string SourceType, string StudentName, DateOnly Date, string Status,
	DateOnly? EndDate = null, string? DecisionReason = null);

public sealed record FinanceNotificationReceiptDto(Guid Id, string ReceiptNumber, bool IsProvisional);
public sealed record FinanceNotificationDueDto(DateOnly DueDate, decimal OutstandingAmount);
public sealed record FinanceNotificationRecordDto(Guid StudentId, Guid AcademicYearId, string StudentName, string Status,
	IReadOnlyList<FinanceNotificationReceiptDto> Receipts, FinanceNotificationDueDto? Due = null);

public sealed record NotificationUnreadCountDto(long UnreadCount);
public sealed record SaveNotificationPreferenceDto(string Category, Guid? StudentId,
	IReadOnlyList<CommunicationChannelType> EnabledChannels, string LanguageCode, bool QuietHoursEnabled,
	string? QuietHoursStart, string? QuietHoursEnd, string? ConcurrencyStamp = null);
public sealed record NotificationPreferenceDto(string Category, Guid? StudentId,
	IReadOnlyList<CommunicationChannelType> EnabledChannels, string LanguageCode, bool QuietHoursEnabled,
	string? QuietHoursStart, string? QuietHoursEnd, string ConcurrencyStamp);
public sealed record NotificationPreferenceCategoryDto(string Category, IReadOnlyList<CommunicationChannelType> Channels);
public sealed record NotificationPreferenceStudentDto(Guid StudentId, string DisplayName);
public sealed record NotificationPreferenceOptionsDto(IReadOnlyList<NotificationPreferenceCategoryDto> Categories,
	IReadOnlyList<NotificationPreferenceStudentDto> Students);

public interface INotificationInboxAppService : IApplicationService
{
	Task<PagedResultDto<NotificationInboxItemDto>> GetListAsync(GetNotificationInboxInput input, CancellationToken cancellationToken = default);
	Task<NotificationUnreadCountDto> GetUnreadCountAsync(CancellationToken cancellationToken = default);
	Task<StudentNotificationRecordDto> GetStudentRecordAsync(Guid id, CancellationToken cancellationToken = default);
	Task<FinanceNotificationRecordDto> GetFinanceRecordAsync(Guid id, CancellationToken cancellationToken = default);
	Task<IReadOnlyList<AnnouncementNotificationDocumentDto>> GetAnnouncementDocumentsAsync(Guid id, CancellationToken cancellationToken = default);
	Task<FileDownloadResult> DownloadAnnouncementDocumentAsync(Guid id, int index, CancellationToken cancellationToken = default);
	Task<NotificationInboxItemDto> MarkReadAsync(Guid id, CancellationToken cancellationToken = default);
	Task<NotificationInboxItemDto> AcknowledgeAsync(Guid id, CancellationToken cancellationToken = default);
}
public interface INotificationPreferenceAppService : IApplicationService
{
	Task<IReadOnlyList<NotificationPreferenceDto>> GetListAsync(CancellationToken cancellationToken = default);
	Task<NotificationPreferenceOptionsDto> GetOptionsAsync(CancellationToken cancellationToken = default);
	Task<NotificationPreferenceDto> SaveAsync(SaveNotificationPreferenceDto input, CancellationToken cancellationToken = default);
}
