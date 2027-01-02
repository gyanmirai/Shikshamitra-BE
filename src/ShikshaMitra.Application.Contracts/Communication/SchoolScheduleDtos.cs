using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;

namespace ShikshaMitra.Communication;

public sealed class SchoolScheduleInput
{
	public Guid Id { get; set; }
	public Guid AcademicYearId { get; set; }
	public string? Version { get; set; }
	public string Kind { get; set; } = string.Empty;
	[StringLength(256)] public string Title { get; set; } = string.Empty;
	[StringLength(80)] public string? Category { get; set; }
	public string? AudienceMode { get; set; }
	public AnnouncementAutoAudienceDto? AutoGroup { get; set; }
	public List<Guid> GroupIds { get; set; } = [];
	public List<SchoolSchedulePersonSelection> People { get; set; } = [];
	public List<Guid> CoOrganizerIds { get; set; } = [];
	public bool OptionalGroup { get; set; }
	public DateTime? StartLocal { get; set; }
	public DateTime? EndLocal { get; set; }
	[StringLength(100)] public string TimeZone { get; set; } = "Asia/Kolkata";
	public bool AllDay { get; set; }
	public SchoolScheduleRepeat? Repeat { get; set; }
	public string LocationMode { get; set; } = "InPerson";
	public Guid? RoomId { get; set; }
	[StringLength(256)] public string? Venue { get; set; }
	[StringLength(2048)] public string? JoinLink { get; set; }
	[StringLength(10000)] public string? Description { get; set; }
	[StringLength(10000)] public string? Agenda { get; set; }
	[StringLength(10000)] public string? Programme { get; set; }
	public string ResponseMode { get; set; } = "CalendarOnly";
	public int? RegistrationClosesMinutesBefore { get; set; }
	public int? Capacity { get; set; }
	public bool CollectGuests { get; set; }
	public int? MaximumGuests { get; set; }
	public string ShowAs { get; set; } = "Busy";
	public bool Private { get; set; }
	public List<int> Reminders { get; set; } = [];
	public List<CommunicationChannelType> Channels { get; set; } = [];
	public AnnouncementChannelFormatDto? InboxFormat { get; set; }
	public AnnouncementChannelFormatDto? EmailFormat { get; set; }
	public List<SchoolScheduleAttachment> Attachments { get; set; } = [];
}

public sealed record SchoolScheduleAttachment(Guid Id, string Name, string ContentType, long Size, string? Token);

public sealed class SchoolScheduleRepeat
{
	public string Frequency { get; set; } = "Weekly";
	public int Interval { get; set; } = 1;
	public List<int> Days { get; set; } = [];
	public string MonthPattern { get; set; } = "Date";
	public int Ordinal { get; set; } = 1;
	public int Weekday { get; set; }
	public string EndMode { get; set; } = "OnDate";
	public DateTime? Until { get; set; }
	public int? Count { get; set; }
}

public sealed record SchoolSchedulePersonSelection(Guid Id, bool Optional, string Kind = "Student");
public sealed record SchoolSchedulePortalAssociation(Guid StudentId, string AccountType);
public sealed record SchoolScheduleInvitee(Guid Id, Guid? UserId, string Name, bool Optional,
	Guid? PortalStudentId = null, string? PortalAccountType = null)
{
	public List<SchoolSchedulePortalAssociation> PortalAssociations { get; init; } = [];
	public string? Email { get; init; }
	public Guid? EmailRecipientId { get; init; }
	public Dictionary<string, string>? Personalization { get; init; }
	public string? GuardianDisplayName { get; init; }
	public string? GuardianStudentName { get; init; }
}
public sealed record SchoolScheduleSlot(string Key, DateTimeOffset Start, DateTimeOffset End);
public sealed record SchoolSchedulePreview(int Recipients, int Required, int Optional, string AudienceVersion,
	List<SchoolScheduleSlot> Dates, int? OccurrenceCount, List<string> Warnings, List<string> Conflicts,
	CommunicationEmailReach? Email = null);
public sealed record SchoolScheduleSave(SchoolScheduleInput Form, bool Schedule, string? AudienceVersion,
	string Scope = "Series", string? OccurrenceKey = null);
public sealed record SchoolScheduleCancel(string Version, string Scope, string? OccurrenceKey);
public sealed record SchoolScheduleListItem(Guid Id, string Kind, string Title, string State,
	SchoolScheduleSlot? Date, bool Recurring, bool CanManage, string Version, int? Invitees, string? Location, string TimeZone, bool AllDay)
{
	public List<string> GroupNames { get; init; } = [];
	public string? DeliveryOccurrenceKey { get; init; }
	public int? SendingCount { get; init; }
	public int? SentCount { get; init; }
	public int? FailedCount { get; init; }
}
public sealed record SchoolScheduleWorkspaceResult(List<SchoolScheduleListItem> Items, int TotalCount, Dictionary<string, int> Counts)
{
	public bool HasSendingDeliveries { get; init; }
}
public sealed record SchoolScheduleDeliveryRow(Guid Id, string RecipientName, string RecipientType,
	CommunicationChannelType Channel, string NotificationType, string Status, DateTimeOffset? SentAt,
	string? FailureReason, bool CanRetry)
{
	public string? StudentName { get; init; }
	public string? GrNumber { get; init; }
	public string? ClassName { get; init; }
	public string? DivisionName { get; init; }
	public DateTimeOffset? LastAttemptAt { get; init; }
}
public sealed record SchoolScheduleDeliveryList(int TotalCount, List<SchoolScheduleDeliveryRow> Items, int RetryableCount);
public sealed record SchoolScheduleDeliveryRetry(Guid AcademicYearId, string? OccurrenceKey, Guid? AttemptId);
public sealed record SchoolScheduleCalendarItem(Guid Id, string Title, string Kind, bool AllDay, SchoolScheduleSlot Date,
	string State, bool Recurring, bool CanManage, string Version, int? Invitees, string? Location, string TimeZone)
{
	public List<string> GroupNames { get; init; } = [];
}
public sealed record SchoolScheduleRoom(Guid Id, string Name, string Status);
public sealed record SchoolScheduleSuggestion(DateTime StartLocal, DateTime EndLocal, int Conflicts, int Unknown);
public sealed record SchoolScheduleDetail(SchoolScheduleInput Form, string State, bool CanManage,
	List<SchoolScheduleSlot> Dates, int Invitees, SchoolScheduleSlot? Occurrence, string? MyResponse,
	int Accepted, int Tentative, int Declined, int Registered, bool CanRespond, string? Resources,
	SchoolScheduleInput? SeriesForm, List<SchoolScheduleAttachment> ResourceFiles,
	int? RemainingFromOccurrence, int? RemainingUpcoming)
{
	public int? ResponseOpportunityCount { get; init; }
}
public sealed record SchoolScheduleDeliverySummary(int RecipientCount, int ReadCount, int AcknowledgedCount,
	List<SchoolScheduleChannelDeliveryCount> ChannelDeliveryCounts);
public sealed record SchoolScheduleChannelDeliveryCount(CommunicationChannelType Channel, int SentCount, int FailedCount, int QueuedCount);
public sealed record SchoolScheduleResponse(string OccurrenceKey, string Response, int Guests = 0, bool EntireSeries = false,
	Guid? StudentId = null);
public sealed record SchoolScheduleResources(string Version, string OccurrenceKey, string? Text, List<SchoolScheduleAttachment>? Files = null);
