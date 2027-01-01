using System;
using System.Diagnostics;
using System.Linq;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Logging;
using ShikshaMitra.Academic.Curriculum;
using ShikshaMitra.Common.Files;
using ShikshaMitra.Finance.Mobile;
using ShikshaMitra.Finance.Notifications;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Students;
using ShikshaMitra.Students.Attendance;
using ShikshaMitra.Students.Notifications;
using ShikshaMitra.Students.Records;
using ShikshaMitra.Transport;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Auditing;
using Volo.Abp.Authorization;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Uow;

namespace ShikshaMitra.Communication.Notifications;

[Authorize, RemoteService(false)]
public class NotificationInboxAppService(NotificationSelfIdentity identity, Lazy<NotificationPersonalStudentAccess> students,
	Lazy<INotificationUnreadSource> unreadSource,
	IRepository<NotificationInboxItem, Guid> inbox, Lazy<IRepository<NotificationDispatch, Guid>> dispatches,
	Lazy<IRepository<CommunicationTemplateRevision, Guid>> revisions, Lazy<IRepository<CommunicationCampaign, Guid>> campaigns,
	Lazy<IRepository<LessonPlan, Guid>> lessonPlans, Lazy<IAttendanceDayRepository> attendanceDays,
	Lazy<IStudentLeaveRepository> studentLeaves, Lazy<StudentNotificationRecordReader> studentRecords,
	Lazy<IRepository<SchoolSchedule, Guid>> schedules) : ApplicationService, INotificationInboxAppService
{
	private const string StoredFilePrefix = "/api/files/";
	private static readonly JsonSerializerOptions AttachmentJsonOptions = new(JsonSerializerDefaults.Web);
	private Dictionary<string, string>? _categories;

	private sealed class OwnedItem
	{
		public required NotificationInboxItem Item { get; init; }
		public required string EventKey { get; init; }
		public Guid? CampaignId { get; init; }
		public CommunicationImportanceLevel? AnnouncementPriority { get; init; }
		public bool FamilyStudentScoped { get; init; }
	}

	private sealed class InboxEntry
	{
		public required NotificationInboxItem Item { get; init; }
		public required string EventKey { get; init; }
		public DateTime? AttendanceDate { get; init; }
		public DateTimeOffset? LeaveStart { get; init; }
		public bool RequiresReview { get; init; }
		public bool HasAnnouncementDocuments { get; init; }
		public bool RequiresAcknowledgement { get; init; }
		public CommunicationImportanceLevel? AnnouncementPriority { get; init; }
		public bool FamilyStudentScoped { get; init; }
	}

	public virtual async Task<PagedResultDto<NotificationInboxItemDto>> GetListAsync(GetNotificationInboxInput input, CancellationToken cancellationToken = default)
	{
		var query = await GetOwnedQueryAsync(cancellationToken);
		if (input.SkipCount < 0 || input.MaxResultCount is < 1 or > 100) throw new BusinessException(NotificationErrorCodes.RecipientIneligible);
		if (input.UnreadOnly) query = query.Where(x => !x.Item.ReadAt.HasValue);
		if (!string.IsNullOrWhiteSpace(input.Category))
		{
			if (input.Category is NotificationInboxItem.AnnouncementSource or NotificationInboxItem.SchoolScheduleSource or
				NotificationInboxItem.AppointmentSource or NotificationInboxItem.SuggestionFeedbackSource or NotificationInboxItem.TransportRequestMessageSource)
				query = query.Where(x => x.Item.DispatchId == null && x.Item.SourceType == input.Category);
			else
			{
				var keys = Categories.Where(pair => pair.Value == input.Category).Select(pair => pair.Key).ToArray();
				query = query.Where(x => x.Item.DispatchId.HasValue && Enumerable.Contains(keys, x.EventKey));
			}
		}
		if (input.ExcludeAcknowledgedAnnouncements)
			query = query.Where(x => x.Item.SourceType != NotificationInboxItem.AnnouncementSource || !x.Item.AcknowledgedAt.HasValue);
		var count = await AsyncExecuter.LongCountAsync(query, cancellationToken);
		var entries = await WithActionsAsync(query);
		var ordered = input.PrioritizeActions
			? entries.OrderByDescending(x => x.RequiresReview || (x.RequiresAcknowledgement && !x.Item.AcknowledgedAt.HasValue))
				.ThenByDescending(x => x.Item.CreationTime)
			: entries.OrderByDescending(x => x.Item.CreationTime);
		var rows = await AsyncExecuter.ToListAsync(ordered.ThenByDescending(x => x.Item.Id).Skip(input.SkipCount)
			.Take(input.MaxResultCount), cancellationToken);
		return new(count, rows.Select(Map).ToArray());
	}

	private sealed class UnreadKind
	{
		public bool Audit { get; init; }
		public bool Payment { get; init; }
		public bool Fee { get; init; }
		// Direct sources have no dispatch. A null source selects the dispatch/revision branch.
		public string? DirectSource { get; init; }
		public bool HasStudent { get; init; }
		public bool StaffMessage { get; init; }
		public bool StudentMessage { get; init; }
	}

	public virtual async Task<NotificationUnreadCountDto> GetUnreadCountAsync(CancellationToken cancellationToken = default)
	{
		var started = Stopwatch.GetTimestamp();
		var owner = await identity.RequireAsync(cancellationToken);
		var verified = Stopwatch.GetTimestamp();
		var badge = await unreadSource.Value.GetAsync();
		var unread = OwnerItems(owner, badge.Items).Where(item => !item.ReadAt.HasValue);
		var prepared = Stopwatch.GetTimestamp();
		// Only resolve access for sources present in this owner's unread set. The probe never grants access.
		var kinds = await AsyncExecuter.ToListAsync(unread
			.Select(item => new UnreadKind
			{
				Audit = item.SourceType == FinanceAuditNotificationEvents.Source,
				Payment = item.SourceType == FinanceNotificationEventKeys.PaymentSource,
				Fee = item.SourceType == FinanceNotificationEventKeys.FeeSource,
				DirectSource = item.DispatchId.HasValue ? null : item.SourceType,
				HasStudent = item.StudentId.HasValue,
				StaffMessage = item.SourceType == NotificationInboxItem.TransportRequestMessageSource && item.ContextKey == "staff",
				StudentMessage = item.SourceType == NotificationInboxItem.TransportRequestMessageSource && item.ContextKey == "student"
			}).Distinct(), cancellationToken);
		cancellationToken.ThrowIfCancellationRequested();
		var probed = Stopwatch.GetTimestamp();
		if (kinds.Count == 0) return Complete(0, probed);

		var hasAudit = kinds.Any(kind => kind.Audit);
		var branches = await GetVisibilityBranchesAsync(owner, unread, hasAudit, cancellationToken, kinds, badge);
		cancellationToken.ThrowIfCancellationRequested();
		var scoped = Stopwatch.GetTimestamp();
		if (branches.Count == 0) return Complete(0, scoped);
		// Source branches are disjoint. Only carry scalar IDs across UNION ALL for the badge.
		var ids = branches.Select(branch => branch.Select(row => row.Item.Id))
			.Aggregate((left, right) => left.Concat(right));
		return Complete(await AsyncExecuter.LongCountAsync(ids, cancellationToken), scoped);

		NotificationUnreadCountDto Complete(long count, long visibilityEnd)
		{
			var ended = Stopwatch.GetTimestamp();
			if (Stopwatch.GetElapsedTime(started, ended) >= TimeSpan.FromSeconds(1))
			{
				// Durations only. Do not log an account, tenant, source, permission or result.
				Logger.LogWarning("SlowUnreadCount IdentityMs={IdentityMs} PrepareMs={PrepareMs} ProbeMs={ProbeMs} VisibilityMs={VisibilityMs} CountMs={CountMs}",
					Stopwatch.GetElapsedTime(started, verified).TotalMilliseconds,
					Stopwatch.GetElapsedTime(verified, prepared).TotalMilliseconds,
					Stopwatch.GetElapsedTime(prepared, probed).TotalMilliseconds,
					Stopwatch.GetElapsedTime(probed, visibilityEnd).TotalMilliseconds,
					Stopwatch.GetElapsedTime(visibilityEnd, ended).TotalMilliseconds);
			}
			return new(count);
		}
	}

	[DisableAuditing]
	public virtual async Task<StudentNotificationRecordDto> GetStudentRecordAsync(Guid id, CancellationToken cancellationToken = default)
	{
		var owned = (await GetOwnedQueryAsync(cancellationToken)).Where(row => row.Item.Id == id);
		var entry = await AsyncExecuter.SingleOrDefaultAsync(owned, cancellationToken);
		if (entry != null && StudentNotificationRecordReader.Supports(entry.Item.SourceType, entry.EventKey) &&
			await studentRecords.Value.ReadAsync(entry.Item, cancellationToken) is { } record)
			return record;
		throw new EntityNotFoundException(typeof(NotificationInboxItem), id);
	}

	[DisableAuditing]
	public virtual async Task<FinanceNotificationRecordDto> GetFinanceRecordAsync(Guid id, CancellationToken cancellationToken = default)
	{
		var owned = (await GetOwnedQueryAsync(cancellationToken)).Where(row => row.Item.Id == id &&
			(row.Item.SourceType == FinanceNotificationEventKeys.PaymentSource || row.Item.SourceType == FinanceNotificationEventKeys.FeeSource));
		var entry = await AsyncExecuter.SingleOrDefaultAsync(owned, cancellationToken);
		if (entry != null && FinanceNotificationEventKeys.Contains(entry.EventKey) &&
			await LazyServiceProvider.LazyGetRequiredService<FinanceNotificationRecordReader>()
				.ReadAsync(entry.Item, entry.EventKey, cancellationToken) is { } record)
			return record;
		throw new EntityNotFoundException(typeof(NotificationInboxItem), id);
	}

	[DisableAuditing]
	public virtual async Task<IReadOnlyList<AnnouncementNotificationDocumentDto>> GetAnnouncementDocumentsAsync(
		Guid id, CancellationToken cancellationToken = default)
	{
		var attachments = await GetOwnedAnnouncementAttachmentsAsync(id, cancellationToken);
		return attachments.Select((file, index) =>
			new AnnouncementNotificationDocumentDto(index, file.Name, file.ContentType, file.SizeInBytes)).ToArray();
	}

	[DisableAuditing]
	public virtual async Task<FileDownloadResult> DownloadAnnouncementDocumentAsync(Guid id, int index,
		CancellationToken cancellationToken = default)
	{
		var attachments = await GetOwnedAnnouncementAttachmentsAsync(id, cancellationToken);
		if (index < 0 || index >= attachments.Count)
			throw new EntityNotFoundException(typeof(NotificationInboxItem), id);
		var attachment = attachments[index];
		var fileName = Uri.UnescapeDataString(attachment.Url[StoredFilePrefix.Length..]);
		if (string.IsNullOrWhiteSpace(fileName) || fileName.Contains("..", StringComparison.Ordinal) ||
			fileName.Any(character => character is '/' or '\\' or '?' or '#' || char.IsControl(character)))
			throw new EntityNotFoundException(typeof(NotificationInboxItem), id);

		var files = LazyServiceProvider.LazyGetRequiredService<IFileStorageAppService>();
		var result = await files.GetAsync(fileName);
		return result with { FileName = attachment.Name };
	}

	private async Task<List<CommunicationAttachmentDto>> GetOwnedAnnouncementAttachmentsAsync(Guid id,
		CancellationToken cancellationToken)
	{
		var owned = (await GetOwnedQueryAsync(cancellationToken)).Where(row =>
			row.Item.Id == id && row.Item.SourceType == NotificationInboxItem.AnnouncementSource);
		var campaignQuery = await campaigns.Value.GetQueryableAsync();
		var attachments = await AsyncExecuter.SingleOrDefaultAsync(
			from row in owned
			join campaign in campaignQuery on row.CampaignId equals (Guid?) campaign.Id
			where campaign.TenantId == row.Item.TenantId
			select campaign.AttachmentsJson, cancellationToken)
			?? throw new EntityNotFoundException(typeof(NotificationInboxItem), id);
		return (JsonSerializer.Deserialize<List<CommunicationAttachmentDto>>(attachments, AttachmentJsonOptions) ?? [])
			.Where(file => file?.Url?.StartsWith(StoredFilePrefix, StringComparison.Ordinal) == true &&
				!string.IsNullOrWhiteSpace(file.Name)).ToList();
	}

	[UnitOfWork(true)]
	public virtual Task<NotificationInboxItemDto> MarkReadAsync(Guid id, CancellationToken cancellationToken = default) => ChangeStateAsync(id, false, cancellationToken);

	[UnitOfWork(true)]
	public virtual Task<NotificationInboxItemDto> AcknowledgeAsync(Guid id, CancellationToken cancellationToken = default) => ChangeStateAsync(id, true, cancellationToken);

	private async Task<NotificationInboxItemDto> ChangeStateAsync(Guid id, bool acknowledge, CancellationToken cancellationToken)
	{
		var owned = (await GetOwnedQueryAsync(cancellationToken)).Where(x => x.Item.Id == id);
		var entry = await AsyncExecuter.FirstOrDefaultAsync(await WithActionsAsync(owned), cancellationToken)
			?? throw new EntityNotFoundException(typeof(NotificationInboxItem), id);
		var row = entry.Item;
		if (acknowledge) row.Acknowledge(DateTimeOffset.UtcNow);
		else row.MarkRead(DateTimeOffset.UtcNow);
		await inbox.UpdateAsync(row, autoSave: true, cancellationToken: cancellationToken);
		return Map(entry);
	}

	private NotificationInboxItemDto Map(InboxEntry entry)
	{
		var row = entry.Item;
		var studentSource = row.StudentId.HasValue && StudentNotificationEventKeys.IsSource(row.SourceType);
		var financeSource = row.StudentId.HasValue && FinanceNotificationEventKeys.IsSource(row.SourceType) &&
			FinanceNotificationEventKeys.Contains(entry.EventKey);
		var financeAuditEvent = row.SourceType == FinanceAuditNotificationEvents.Source &&
			FinanceAuditNotificationEvents.Find(entry.EventKey) != null;
		var hasGuardianRecord = studentSource && StudentNotificationRecordReader.Supports(row.SourceType, entry.EventKey);
		var isDigest = entry.EventKey == StudentNotificationEventKeys.LowAttendanceDigest &&
			row.SourceType == StudentNotificationEventKeys.DigestSource;
		var isLifecycle = StudentLifecycleNotificationRecords.SourceFor(entry.EventKey) == row.SourceType;
		var isDirectNotice = !row.DispatchId.HasValue && row.SourceType is
			NotificationInboxItem.AnnouncementSource or NotificationInboxItem.SchoolScheduleSource or NotificationInboxItem.AppointmentSource or
			NotificationInboxItem.SuggestionFeedbackSource or NotificationInboxItem.TransportRequestMessageSource;
		var isAppointment = row.SourceType == NotificationInboxItem.AppointmentSource;
		var isSuggestionFeedback = row.SourceType == NotificationInboxItem.SuggestionFeedbackSource;
		var isTransportRequestMessage = row.SourceType == NotificationInboxItem.TransportRequestMessageSource;
		var isTransportRiderNotice = row.StudentId.HasValue && TransportNotificationEventKeys.IsGuardianSource(row.SourceType);
		// The owned-list query has already revalidated the active family association.
		// Only expose source IDs which have a corresponding mobile academic record.
		var academicSource = entry.FamilyStudentScoped && row.SourceId != Guid.Empty &&
			IsMobileAcademicSource(row.SourceType, entry.EventKey);
		var link = entry.HasAnnouncementDocuments
			? $"/dashboard?openNotifications=1&announcementDocuments={row.Id:D}"
			: SafeLink(row.RelativeLink);
		return new(row.Id, row.Title, row.Body, link, row.CreationTime, row.ReadAt,
			row.AcknowledgedAt, entry.RequiresReview, entry.RequiresAcknowledgement)
		{
			HasAnnouncementDocuments = entry.HasAnnouncementDocuments,
			Category = isDirectNotice ? row.SourceType : GetCategory(entry.EventKey),
			AnnouncementPriority = entry.AnnouncementPriority?.ToString(),
			SourceType = studentSource || isLifecycle || financeSource || isAppointment || isSuggestionFeedback || isTransportRequestMessage || isTransportRiderNotice || academicSource ? row.SourceType : null,
			SourceId = studentSource || isLifecycle || financeSource || isAppointment || isSuggestionFeedback || isTransportRequestMessage || isTransportRiderNotice || academicSource ? row.SourceId : null,
			StudentId = studentSource || financeSource || isAppointment || isTransportRequestMessage || isTransportRiderNotice || entry.FamilyStudentScoped ? row.StudentId : null,
			EventKey = hasGuardianRecord || isDigest || isLifecycle || financeSource || financeAuditEvent || isTransportRiderNotice || academicSource ? entry.EventKey : null,
			SchoolDate = hasGuardianRecord ? (entry.AttendanceDate, entry.LeaveStart) switch
			{
				(DateTime date, _) => DateOnly.FromDateTime(date),
				(_, DateTimeOffset start) => StudentNotificationRecordReader.SchoolDate(start),
				_ => null
			} : null
		};
	}

	private static bool IsMobileAcademicSource(string sourceType, string eventKey) =>
		(sourceType is "Academic.Homework" or "Academic.Assignment" or "Academic.Exam" or
			"Academic.Result" or "Academic.Timetable" or "Academic.Calendar") &&
		eventKey.StartsWith(sourceType + ".", StringComparison.Ordinal);

	private string? GetCategory(string eventKey) => Categories.GetValueOrDefault(eventKey);

	private Dictionary<string, string> Categories =>
		_categories ??= LazyServiceProvider.LazyGetRequiredService<IEnumerable<INotificationEventDefinitionProvider>>()
			.SelectMany(provider => provider.GetAll())
			.GroupBy(definition => definition.EventKey, StringComparer.Ordinal)
			.Select(group => new { group.Key, Categories = group.Select(NotificationPreferenceAppService.CategoryKey).Distinct(StringComparer.Ordinal).ToArray() })
			.Where(group => group.Categories.Length == 1)
			.ToDictionary(group => group.Key, group => group.Categories[0], StringComparer.Ordinal);

	private async Task<IQueryable<InboxEntry>> WithActionsAsync(IQueryable<OwnedItem> items)
	{
		var plans = await lessonPlans.Value.GetQueryableAsync();
		var campaignQuery = await campaigns.Value.GetQueryableAsync();
		var days = await attendanceDays.Value.GetQueryableAsync();
		var leaves = await studentLeaves.Value.GetQueryableAsync();
		return items.Select(x => new InboxEntry
		{
			Item = x.Item,
			EventKey = x.EventKey,
			AnnouncementPriority = x.AnnouncementPriority,
			FamilyStudentScoped = x.FamilyStudentScoped,
			AttendanceDate = x.Item.SourceType == StudentNotificationEventKeys.AttendanceSource && x.Item.StudentId.HasValue
				? days.Where(day => day.Id == x.Item.SourceId && day.TenantId == x.Item.TenantId && day.IsSubmitted && !day.IsDeleted)
					.Select(day => (DateTime?) day.Date).FirstOrDefault()
				: null,
			LeaveStart = x.Item.SourceType == StudentNotificationEventKeys.LeaveSource && x.Item.StudentId.HasValue
				? leaves.Where(leave => leave.Id == x.Item.SourceId && leave.TenantId == x.Item.TenantId &&
					leave.StudentId == x.Item.StudentId.Value && !leave.IsDeleted)
					.Select(leave => (DateTimeOffset?) leave.LeaveDate).FirstOrDefault()
				: null,
			RequiresReview = x.EventKey == AcademicNotificationEventKeys.LessonPlanChangesRequested &&
				x.Item.SourceType != NotificationCampaignTypes.AcademicTemplateTestSource &&
				plans.Any(plan => plan.Id == x.Item.SourceId && plan.TenantId == x.Item.TenantId && !plan.IsDeleted &&
					plan.Status == LessonPlanStatus.NeedsChanges && plan.ReviewedAt <= x.Item.CreationTime),
			HasAnnouncementDocuments = x.Item.SourceType == NotificationInboxItem.AnnouncementSource &&
				campaignQuery.Any(campaign => campaign.Id == x.CampaignId && campaign.TenantId == x.Item.TenantId &&
					!campaign.IsDeleted && campaign.AttachmentsJson != "[]"),
			RequiresAcknowledgement = campaignQuery.Any(campaign => campaign.Id == x.CampaignId &&
				campaign.TenantId == x.Item.TenantId && !campaign.IsDeleted && campaign.RequiresAcknowledgement)
		});
	}

	private async Task<IQueryable<NotificationInboxItem>> GetOwnerItemsAsync(NotificationSelfContext owner) =>
		OwnerItems(owner, await inbox.GetQueryableAsync());

	private static IQueryable<NotificationInboxItem> OwnerItems(NotificationSelfContext owner, IQueryable<NotificationInboxItem> items) =>
		items.Where(item => item.TenantId == owner.TenantId &&
			item.UserId == owner.UserId && !item.IsDeleted);

	private async Task<IQueryable<OwnedItem>> GetOwnedQueryAsync(CancellationToken cancellationToken)
	{
		var owner = await identity.RequireAsync(cancellationToken);
		var items = await GetOwnerItemsAsync(owner);
		var hasAudit = await AsyncExecuter.AnyAsync(items.Where(item =>
			item.SourceType == FinanceAuditNotificationEvents.Source), cancellationToken);
		return await ApplyVisibilityAsync(owner, items, hasAudit, cancellationToken);
	}

	internal async Task<bool> CanDeliverDirectAsync(Guid inboxId, CancellationToken cancellationToken)
	{
		var owner = await identity.RequireAsync(cancellationToken);
		var items = (await GetOwnerItemsAsync(owner)).Where(item => item.Id == inboxId && item.DispatchId == null);
		return await AsyncExecuter.AnyAsync(await ApplyVisibilityAsync(owner, items, false, cancellationToken), cancellationToken);
	}

	private async Task<IQueryable<OwnedItem>> ApplyVisibilityAsync(NotificationSelfContext owner,
		IQueryable<NotificationInboxItem> ownerItems, bool hasAudit, CancellationToken cancellationToken)
	{
		var branches = await GetVisibilityBranchesAsync(owner, ownerItems, hasAudit, cancellationToken);
		return branches.Aggregate((left, right) => left.Concat(right));
	}

	private async Task<List<IQueryable<OwnedItem>>> GetVisibilityBranchesAsync(NotificationSelfContext owner,
		IQueryable<NotificationInboxItem> ownerItems, bool hasAudit, CancellationToken cancellationToken,
		IReadOnlyList<UnreadKind>? unreadKinds = null, NotificationUnreadQueries? badge = null)
	{
		var branches = new List<IQueryable<OwnedItem>>();
		bool Includes(string? source) => unreadKinds == null || unreadKinds.Any(kind => kind.DirectSource == source);

		// Guardian audit checks can require links even without a student on the notification.
		// Staff transport uses enrollment scope. Missing branches cannot grant access to new rows.
		var needsLinks = unreadKinds == null || (hasAudit && owner.IsVerifiedPortalAccount) || unreadKinds.Any(kind => kind.HasStudent &&
			!(kind.DirectSource == NotificationInboxItem.TransportRequestMessageSource && kind.StaffMessage));
		var noStudents = ownerItems.Where(_ => false).Select(item => item.Id);
		async Task<IQueryable<Guid>> StudentIdsAsync(string accountType)
		{
			if (!needsLinks) return noStudents;
			if (badge == null) return await students.Value.GetStudentIdsQueryAsync(owner, accountType);
			return NotificationPersonalStudentAccess.StudentIdsQuery(owner, accountType, badge.Links, badge.Students,
				badge.Reviews, badge.Restrictions.Where(x => x.TenantId == owner.TenantId && x.IsOff));
		}
		var guardians = await StudentIdsAsync("guardian");
		var self = await StudentIdsAsync("student");

		if (Includes(null))
		{
			var checkReceipts = unreadKinds == null || unreadKinds.Any(kind => kind.Payment);
			var checkPayments = unreadKinds == null || hasAudit || unreadKinds.Any(kind => kind.Payment || kind.Fee);
			var canViewPayments = false;
			var canViewReceipts = false;
			if (owner.IsVerifiedPortalAccount && checkPayments)
			{
				var permissions = LazyServiceProvider.LazyGetRequiredService<IPermissionChecker>();
				string[] names = checkReceipts ? [MobileFinancePermissions.View, MobileFinancePermissions.ViewReceipts]
					: [MobileFinancePermissions.View];
				var grants = (await permissions.IsGrantedAsync(names)).Result;
				canViewPayments = grants.TryGetValue(MobileFinancePermissions.View, out var payment) && payment == PermissionGrantResult.Granted;
				canViewReceipts = checkReceipts && grants.TryGetValue(MobileFinancePermissions.ViewReceipts, out var receipt) &&
					receipt == PermissionGrantResult.Granted;
			}
			var auditKeys = Array.Empty<string>();
			var visibleAuditIds = ownerItems.Where(_ => false).Select(x => x.Id);
			if (hasAudit && (canViewPayments || !owner.IsVerifiedPortalAccount))
			{
				var auditVisibility = LazyServiceProvider.LazyGetRequiredService<FinanceAuditNotificationVisibility>();
				auditKeys = await auditVisibility.ReadableKeysAsync(staffOnly: !owner.IsVerifiedPortalAccount);
				if (auditKeys.Length != 0)
					visibleAuditIds = owner.IsVerifiedPortalAccount ? await auditVisibility.VisibleForGuardiansAsync(owner.TenantId, guardians, badge)
						: await auditVisibility.VisibleForStaffAsync(owner.TenantId, badge: badge);
			}
			var dispatchedItems = from item in ownerItems
								  join dispatch in badge?.Dispatches ?? await dispatches.Value.GetQueryableAsync() on item.DispatchId equals (Guid?) dispatch.Id
								  join revision in badge?.Revisions ?? await revisions.Value.GetQueryableAsync() on dispatch.TemplateRevisionId equals revision.Id
								  where item.TenantId == owner.TenantId && item.UserId == owner.UserId && !item.IsDeleted &&
									  dispatch.TenantId == owner.TenantId && !dispatch.IsDeleted && revision.TenantId == owner.TenantId &&
									  !revision.IsDeleted &&
									  ((item.SourceType != StudentNotificationEventKeys.AttendanceSource && item.SourceType != StudentNotificationEventKeys.LeaveSource &&
										  item.SourceType != FinanceNotificationEventKeys.PaymentSource && item.SourceType != FinanceNotificationEventKeys.FeeSource &&
										  item.SourceType != TransportNotificationEventKeys.Source && item.SourceType != TransportNotificationEventKeys.MemberSource &&
										  item.SourceType != TransportNotificationEventKeys.AttendanceSource && item.SourceType != TransportNotificationEventKeys.FeeSource) ||
										  (owner.IsVerifiedPortalAccount && (revision.RecipientKind == "Guardian" ||
										   revision.RecipientKind == "StudentAccount" && (item.SourceType == TransportNotificationEventKeys.Source ||
											  item.SourceType == TransportNotificationEventKeys.MemberSource || item.SourceType == TransportNotificationEventKeys.AttendanceSource)))) &&
									  (item.SourceType != FinanceNotificationEventKeys.PaymentSource ||
										  (revision.EventKey == FinanceNotificationEventKeys.ReceiptIssued ? canViewReceipts : canViewPayments)) &&
									  (item.SourceType != FinanceNotificationEventKeys.FeeSource || canViewPayments) &&
									  (item.SourceType != FinanceAuditNotificationEvents.Source ||
										  (Enumerable.Contains(auditKeys, revision.EventKey) && visibleAuditIds.Contains(item.SourceId))) &&
									  (item.SourceType == NotificationCampaignTypes.AcademicTemplateTestSource ? !item.StudentId.HasValue :
									   revision.IsPublished && (revision.RecipientKind == "Guardian" ? item.StudentId.HasValue && guardians.Contains(item.StudentId.Value) :
									   revision.RecipientKind == "StudentAccount" ? item.StudentId.HasValue && self.Contains(item.StudentId.Value) : true))
								  select new OwnedItem { Item = item, EventKey = revision.EventKey, CampaignId = dispatch.CampaignId, AnnouncementPriority = null,
									  FamilyStudentScoped = owner.IsVerifiedPortalAccount && item.StudentId.HasValue &&
										  (revision.RecipientKind == "Guardian" || revision.RecipientKind == "StudentAccount") };
			branches.Add(dispatchedItems);
		}

		if (Includes(NotificationInboxItem.AnnouncementSource))
		{
			var announcements = from item in ownerItems
								join campaign in badge?.Campaigns ?? await campaigns.Value.GetQueryableAsync() on item.SourceId equals campaign.Id
								where item.DispatchId == null && item.SourceType == NotificationInboxItem.AnnouncementSource &&
									campaign.TenantId == owner.TenantId && campaign.PublishedAt.HasValue && !campaign.IsDeleted &&
									campaign.Status != CommunicationCampaignStatus.Cancelled &&
									(!item.StudentId.HasValue || owner.IsVerifiedPortalAccount &&
										(item.ContextKey == "student" && self.Contains(item.StudentId.Value) ||
										 item.ContextKey == "guardian" && guardians.Contains(item.StudentId.Value)))
								select new OwnedItem
								{
									Item = item,
									EventKey = NotificationInboxItem.AnnouncementSource,
									CampaignId = campaign.Id,
									AnnouncementPriority = campaign.ImportanceLevel,
									FamilyStudentScoped = owner.IsVerifiedPortalAccount && item.StudentId.HasValue
								};
			branches.Add(announcements);
		}

		if (Includes(NotificationInboxItem.SchoolScheduleSource))
		{
			var scheduleNotices = from item in ownerItems
								  join schedule in badge?.Schedules ?? await schedules.Value.GetQueryableAsync() on item.SourceId equals schedule.Id
								  where item.DispatchId == null && item.SourceType == NotificationInboxItem.SchoolScheduleSource &&
									  schedule.TenantId == owner.TenantId && schedule.Scheduled &&
									  (!item.StudentId.HasValue || owner.IsVerifiedPortalAccount &&
										  (item.ContextKey == "student" && self.Contains(item.StudentId.Value) ||
										   item.ContextKey == "guardian" && guardians.Contains(item.StudentId.Value)))
								  select new OwnedItem { Item = item, EventKey = NotificationInboxItem.SchoolScheduleSource, CampaignId = null, AnnouncementPriority = null,
								  FamilyStudentScoped = owner.IsVerifiedPortalAccount && item.StudentId.HasValue };
			branches.Add(scheduleNotices);
		}

		if (Includes(NotificationInboxItem.AppointmentSource))
		{
			var appointments = badge?.Appointments ?? await LazyServiceProvider.LazyGetRequiredService<IRepository<FamilyAppointment, Guid>>().GetQueryableAsync();
			var appointmentNotices = from item in ownerItems
									 join appointment in appointments on item.SourceId equals appointment.Id
									 where item.DispatchId == null && item.SourceType == NotificationInboxItem.AppointmentSource &&
										 appointment.TenantId == owner.TenantId && appointment.RequesterId == owner.UserId &&
										 item.StudentId == appointment.StudentId && owner.IsVerifiedPortalAccount &&
										 item.ContextKey == "guardian" && guardians.Contains(appointment.StudentId)
									 select new OwnedItem { Item = item, EventKey = NotificationInboxItem.AppointmentSource, CampaignId = null, AnnouncementPriority = null, FamilyStudentScoped = true };
			branches.Add(appointmentNotices);
		}

		if (owner.IsVerifiedPortalAccount && Includes(NotificationInboxItem.SuggestionFeedbackSource))
		{
			var suggestions = badge?.Suggestions ?? await LazyServiceProvider.LazyGetRequiredService<IRepository<FamilySuggestion, Guid>>().GetQueryableAsync();
			var suggestionNotices = from item in ownerItems
									join suggestion in suggestions on item.SourceId equals suggestion.Id
									where item.DispatchId == null && item.SourceType == NotificationInboxItem.SuggestionFeedbackSource &&
										suggestion.TenantId == owner.TenantId && suggestion.SenderId == owner.UserId
									select new OwnedItem { Item = item, EventKey = NotificationInboxItem.SuggestionFeedbackSource, CampaignId = null, AnnouncementPriority = null, FamilyStudentScoped = false };
			branches.Add(suggestionNotices);
		}
		var hasTransportMessages = unreadKinds != null ? Includes(NotificationInboxItem.TransportRequestMessageSource) : await AsyncExecuter.AnyAsync(ownerItems.Where(item =>
			item.SourceType == NotificationInboxItem.TransportRequestMessageSource), cancellationToken);
		if (!hasTransportMessages) return branches;
		var transport = badge?.Transport.Value;
		var transportMessages = transport?.Messages ?? await LazyServiceProvider.LazyGetRequiredService<IRepository<TransportRequestMessage, Guid>>().GetQueryableAsync();
		var transportApplications = transport?.Applications ?? await LazyServiceProvider.LazyGetRequiredService<IRepository<TransportApplication, Guid>>().GetQueryableAsync();
		var transportCancellations = transport?.Cancellations ?? await LazyServiceProvider.LazyGetRequiredService<IRepository<TransportCancellationRequest, Guid>>().GetQueryableAsync();
		var validMessages = transportMessages.Where(message => message.TenantId == owner.TenantId &&
			(transportApplications.Any(request => request.TenantId == owner.TenantId && request.Id == message.RequestId &&
				request.StudentId == message.StudentId && request.AcademicYearId == message.AcademicYearId) ||
			transportCancellations.Any(request => request.TenantId == owner.TenantId && request.Id == message.RequestId &&
				request.StudentId == message.StudentId && request.AcademicYearId == message.AcademicYearId)));
		var messageItems = ownerItems.Where(item => item.DispatchId == null &&
			item.SourceType == NotificationInboxItem.TransportRequestMessageSource);
		if (unreadKinds == null || unreadKinds.Any(kind => kind.StaffMessage))
		{
			var staffMessages = await VisibleStaffMessagesAsync(owner, validMessages, badge);
			branches.Add(from item in messageItems
				join message in staffMessages on item.SourceId equals message.Id
				where item.ContextKey == "staff" && item.StudentId == message.StudentId
				select new OwnedItem { Item = item, EventKey = NotificationInboxItem.TransportRequestMessageSource, CampaignId = null, AnnouncementPriority = null, FamilyStudentScoped = false });
		}
		if (owner.IsVerifiedPortalAccount && (unreadKinds == null || unreadKinds.Any(kind =>
			kind.DirectSource == NotificationInboxItem.TransportRequestMessageSource && !kind.StaffMessage)))
		{
			var transportSelfIds = unreadKinds == null || unreadKinds.Any(kind => kind.StudentMessage)
				? (await LazyServiceProvider.LazyGetRequiredService<ShikshaMitra.Students.Portal.StudentPortalAccessService>().GetMyStudentsAsync())
					.Where(row => row.AccountType == "student").Select(row => row.StudentId).Distinct().ToArray()
				: Array.Empty<Guid>();
			branches.Add(from item in messageItems
				join message in validMessages on item.SourceId equals message.Id
				where item.StudentId == message.StudentId &&
					(item.ContextKey == "guardian" && guardians.Contains(message.StudentId) ||
					 item.ContextKey == "student" && (self.Contains(message.StudentId) || Enumerable.Contains(transportSelfIds, message.StudentId)))
				select new OwnedItem { Item = item, EventKey = NotificationInboxItem.TransportRequestMessageSource, CampaignId = null, AnnouncementPriority = null, FamilyStudentScoped = true });
		}
		return branches;
	}

	private async Task<IQueryable<TransportRequestMessage>> VisibleStaffMessagesAsync(NotificationSelfContext owner,
		IQueryable<TransportRequestMessage> messages, NotificationUnreadQueries? badge)
	{
		if (!await AuthorizationService.IsGrantedAsync(TransportRequestLifecycleAccess.ViewPermission)) return messages.Where(_ => false);
		if (badge == null)
		{
			var records = await LazyServiceProvider.LazyGetRequiredService<IStudentRepository>().GetQueryableWithoutAutoIncludesAsync();
			var scoped = await LazyServiceProvider.LazyGetRequiredService<StudentScopeAccessService>().ApplyCurrentUserScopeAsync(records);
			var history = await LazyServiceProvider.LazyGetRequiredService<StudentRecordsEnrollmentScopeService>().GetQueryableAsync();
			return TransportRequestLifecycleAccess.FilterStaffMessages(messages, scoped, history);
		}

		// NotificationSelfIdentity just verified the active school account. Use its live scope for both placements.
		var scope = await LazyServiceProvider.LazyGetRequiredService<IUserScopeAccessService>().GetCurrentUserScopeAsync();
		if (scope.TenantId != owner.TenantId || scope.UserId != owner.UserId) return messages.Where(_ => false);
		var current = StudentScopeAccessService.ApplyScope(badge.Students.Where(student => student.TenantId == owner.TenantId), scope);
		var transport = badge.Transport.Value;
		var enrollments = StudentRecordsEnrollmentScopeService.ApplyEnrollmentScope(owner.TenantId, scope,
			transport.Enrollments, transport.Standards, transport.Stages, transport.Mediums, transport.Boards);
		return TransportRequestLifecycleAccess.FilterStaffMessages(messages, current, enrollments);
	}

	private static string? SafeLink(string value) => value.StartsWith('/') && !value.StartsWith("//", StringComparison.Ordinal) &&
		!value.Contains('\\') && !value.Any(char.IsControl) && Uri.TryCreate(value, UriKind.Relative, out _) ? value : null;
}
