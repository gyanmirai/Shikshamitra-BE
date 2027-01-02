using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.Extensions.Configuration;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Application.Communication;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Communication.Settings;
using Volo.Abp;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Guids;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;

namespace ShikshaMitra.Communication;

internal sealed record SchoolScheduleNotice(string Action, string Title, string? Key, DateTimeOffset Start,
	DateTimeOffset Due, DateTimeOffset Expires, List<SchoolScheduleInvitee>? People, CommunicationChannelType[] Channels,
	bool DirectInbox = false, string? Kind = null, string? Message = null,
	AnnouncementChannelFormatDto? InboxFormat = null, DateTimeOffset? End = null,
	string? TimeZone = null, string? ActionLink = null, bool DirectEmail = false, bool EmailQueued = false,
	AnnouncementChannelFormatDto? EmailFormat = null)
{
	public List<string>? OccurrenceKeys { get; init; }
	public string? DocumentLinks { get; init; }
	public bool Private { get; init; }
	public bool Superseded { get; init; }
	public bool SupersededInPart { get; init; }
	public List<SchoolScheduleDirectDelivery>? DirectDeliveries { get; init; }
	public bool RulesQueued { get; init; }
	internal DateTimeOffset DeliveryExpiry => Action == "Reminder" ? Expires : DateTimeOffset.MaxValue;
	internal bool IsCurrent(DateTimeOffset now) => !Superseded && !SupersededInPart && DeliveryExpiry > now;
	internal CommunicationChannelType[] RuleChannels => Channels.Where(channel =>
		(!DirectInbox || channel != CommunicationChannelType.InApp) &&
		(!DirectEmail || channel != CommunicationChannelType.Email)).ToArray();
}

public sealed record SchoolScheduleDeliveryArgs(Guid TenantId, Guid ScheduleId, string Revision);
public sealed record SchoolScheduleNoticeBatchArgs(Guid TenantId, Guid ScheduleId, List<string> Revisions);

[RemoteService(false)]
public sealed class SchoolScheduleNotifications(IBackgroundJobManager jobs, SchoolScheduleInboxDelivery inbox, IConfiguration configuration) : ITransientDependency
{
	internal async Task QueueAsync(SchoolSchedule entry, SchoolScheduleState state, SchoolScheduleInput form,
		IReadOnlyCollection<SchoolScheduleInvitee> invitees, IReadOnlyList<SchoolScheduleSlot> dates,
		string action, DateTimeOffset now, string? occurrenceKey = null)
	{
		if (entry.TenantId is not { } tenantId || dates.Count == 0 || invitees.Count == 0 || form.Channels.Count == 0) return;
		var channels = form.Channels.Distinct().ToArray();
		var directEmail = channels.Contains(CommunicationChannelType.Email);
		var people = invitees.ToList();
		if (people.Count == 0) return;
		var revisions = new List<string>();
		var primary = dates[0];
		var notificationTitle = form.Private ? $"Private {form.Kind.ToLowerInvariant()}" : form.Title;
		var directInbox = channels.Contains(CommunicationChannelType.InApp);
		var message = form.Private || action == "Cancelled" || string.IsNullOrWhiteSpace(form.Description)
			? null : AnnouncementFormatRenderer.PlainMessage(form.Description);
		var format = directInbox && !form.Private && action != "Cancelled" ? form.InboxFormat : null;
		var emailFormat = directEmail && !form.Private && action != "Cancelled" ? form.EmailFormat : null;
		if (format is not null || emailFormat is not null) message = SchoolScheduleInboxDelivery.TemplateMessage(form);
		var immediate = new SchoolScheduleNotice(action, notificationTitle, occurrenceKey, primary.Start, now,
			action == "Cancelled" ? now.AddDays(7) : dates[^1].End, people, channels, directInbox, form.Kind, message,
			format, primary.End.AddDays(form.AllDay ? -1 : 0), form.TimeZone, form.Private ? null : form.JoinLink, directEmail,
			EmailFormat: emailFormat)
		{
			Private = form.Private,
			OccurrenceKeys = dates.Select(date => date.Key).ToList(),
			DocumentLinks = action != "Cancelled" ? DocumentLinks(primary) : null
		};
		var revision = Add(immediate);
		if (directInbox) await inbox.DeliverAsync(entry, state, state.Notices[revision], revision);
		if (directEmail || immediate.RuleChannels.Length > 0) revisions.Add(revision);
		if (action != "Cancelled") foreach (var date in dates)
		{
			foreach (var reminder in form.Reminders)
			{
				var due = date.Start.AddMinutes(-reminder);
				if (due > now) revisions.Add(Add(new("Reminder", notificationTitle, date.Key, date.Start,
					due, date.Start, null, channels, directInbox, form.Kind, TimeZone: form.TimeZone,
					ActionLink: form.Private ? null : form.JoinLink, DirectEmail: directEmail)
					{ Private = form.Private, DocumentLinks = DocumentLinks(date) }));
			}
		}
		if (revisions.Count > 0)
			await jobs.EnqueueAsync(new SchoolScheduleNoticeBatchArgs(tenantId, entry.Id, revisions));

		string? DocumentLinks(SchoolScheduleSlot date) => form.Private ? null : string.Join("\n", form.Attachments
			.Select(file => (file.Name, Link: AnnouncementFormatRenderer.AbsoluteDocumentLink(configuration["App:ClientUrl"],
				$"/api/communication/documents?schedule={entry.Id:D}&file={file.Id:D}&occurrence={Uri.EscapeDataString(date.Key)}")))
			.Where(file => file.Link != null).Select(file => AnnouncementFormatRenderer.DocumentLine(file.Name, file.Link!)));

		string Add(SchoolScheduleNotice notice)
		{
			var key = Guid.NewGuid().ToString("N");
			state.Notices[key] = notice with
			{
				DirectDeliveries = SchoolScheduleDirectDelivery.Create(notice, notice.People ?? invitees.ToList())
			};
			return key;
		}
	}

	internal static void Supersede(SchoolScheduleState state, string? key, bool following, DateTimeOffset now)
	{
		foreach (var item in state.Notices.Where(item => item.Value.Action != "Cancelled" &&
			(key is null || item.Value.Key == key || following && string.CompareOrdinal(item.Value.Key, key) >= 0)).ToArray())
			state.Notices[item.Key] = item.Value with { Superseded = true };
		if (key is not null)
			foreach (var item in state.Notices.Where(item => item.Value.Action is "Invited" or "Updated" && item.Value.Key is null &&
				(item.Value.OccurrenceKeys is null || item.Value.OccurrenceKeys.Any(date => date == key || following && string.CompareOrdinal(date, key) >= 0))).ToArray())
				state.Notices[item.Key] = item.Value with { SupersededInPart = true };
	}
}

public sealed class SchoolScheduleNoticeBatchJob(IRepository<SchoolSchedule, Guid> entries, ICurrentTenant tenant,
	IUnitOfWorkManager units, IBackgroundJobManager jobs) : AsyncBackgroundJob<SchoolScheduleNoticeBatchArgs>, ITransientDependency
{
	public override async Task ExecuteAsync(SchoolScheduleNoticeBatchArgs args)
	{
		using var school = tenant.Change(args.TenantId);
		using var uow = units.Begin(new AbpUnitOfWorkOptions { IsTransactional = true }, requiresNew: true);
		var entry = await entries.FindAsync(args.ScheduleId);
		if (entry is not { Scheduled: true } || entry.TenantId != args.TenantId) return;
		var notices = SchoolScheduleState.Read(entry).Notices;
		var now = DateTimeOffset.UtcNow;
		foreach (var revision in args.Revisions)
		{
			if (!notices.TryGetValue(revision, out var notice) || !notice.IsCurrent(now)) continue;
			await jobs.EnqueueAsync(new SchoolScheduleDeliveryArgs(args.TenantId, args.ScheduleId, revision),
				delay: notice.Due > now ? notice.Due - now : null);
		}
		await uow.CompleteAsync();
	}
}

public sealed class SchoolScheduleDeliveryJob(IRepository<SchoolSchedule, Guid> entries, ICurrentTenant tenant,
	IUnitOfWorkManager units, INotificationIntentWriter writer, SchoolScheduleNotificationSource source, SchoolScheduleInboxDelivery inbox,
	SchoolScheduleEmailDelivery email, ICommunicationSettingsLock writeLock, IBackgroundJobManager jobs) : AsyncBackgroundJob<SchoolScheduleDeliveryArgs>, ITransientDependency
{
	public override async Task ExecuteAsync(SchoolScheduleDeliveryArgs args)
	{
		using var school = tenant.Change(args.TenantId);
		using var uow = units.Begin(new AbpUnitOfWorkOptions { IsTransactional = true }, requiresNew: true);
		await writeLock.AcquireAsync(args.TenantId, $"schedule-notice:{args.ScheduleId:N}");
		var entry = await entries.FindAsync(args.ScheduleId);
		if (entry is not { Scheduled: true } || entry.TenantId != args.TenantId) return;
		var state = SchoolScheduleState.Read(entry);
		var notice = state.Notices.GetValueOrDefault(args.Revision);
		if (notice is null || !notice.IsCurrent(DateTimeOffset.UtcNow)) return;
		if (notice.Action == "Reminder" && (notice.Key is null || state.Occurrence(notice.Key)?.Start != notice.Start)) return;
		if (notice.DirectInbox && notice.Action == "Reminder")
			await inbox.DeliverAsync(entry, state, notice, args.Revision);
		if (notice.RuleChannels.Length > 0 && !notice.RulesQueued)
		{
			var recipients = await source.RecipientsAsync(state, notice);
			if (recipients.Count > 0)
				await writer.WriteAsync(new NotificationEventInput(SchoolScheduleNotificationSource.Event, SchoolScheduleNotificationSource.Source,
					entry.Id, args.Revision, notice.Due, recipients,
					entry.OrganizerId, ExpiresAt: notice.DeliveryExpiry), CancellationToken.None);
			notice = notice with { RulesQueued = true };
		}
		if (notice.DirectEmail && !notice.EmailQueued)
		{
			if (notice.DirectDeliveries is null)
				await email.QueueAsync(notice, notice.People ?? state.AudienceFor(notice.Key));
			else
				foreach (var delivery in notice.DirectDeliveries.Where(row => row.Channel == CommunicationChannelType.Email && row.Status == "Sending"))
					await jobs.EnqueueAsync(new SchoolScheduleDirectDeliveryArgs(args.TenantId, args.ScheduleId, args.Revision, delivery.Id, delivery.AttemptNumber));
			notice = notice with { EmailQueued = true };
		}
		state.Notices[args.Revision] = notice;
		state.SaveDeliveryDetails(entry);
		await entries.UpdateAsync(entry);
		await uow.CompleteAsync();
	}
}

[RemoteService(false), ExposeServices(typeof(SchoolScheduleNotificationSource))]
public sealed class SchoolScheduleNotificationSource(IRepository<SchoolSchedule, Guid> entries, ICurrentTenant tenant, SchoolScheduleAccounts accounts,
	ITenantStore tenants)
	: INotificationSourceDefinition, ITransientDependency
{
	internal const string Event = "Academic.SchoolSchedule.Notice";
	internal const string Source = NotificationInboxItem.SchoolScheduleSource;
	private const string Selector = "ScheduleInvitee";
	internal static readonly NotificationEventDefinition Definition = new(Event, "Calendar", Source, Source, 1,
		NotificationTriggerType.Change, NotificationDeliveryProfile.Routine, [Selector],
		[CommunicationChannelType.InApp, CommunicationChannelType.Email, CommunicationChannelType.Sms, CommunicationChannelType.WhatsApp],
		[new("school_name", NotificationVariableType.Text, true, NotificationVariableSensitivity.Public),
		 new("source_link", NotificationVariableType.Link, true, NotificationVariableSensitivity.AuthenticatedLink),
		 new("schedule_title", NotificationVariableType.Text, true, NotificationVariableSensitivity.Personal),
		 new("schedule_action", NotificationVariableType.Text, true, NotificationVariableSensitivity.Public),
		 new("schedule_start", NotificationVariableType.DateTime, true, NotificationVariableSensitivity.Personal)], ["schedule"]);

	public static IReadOnlyCollection<string> SupportedEvents { get; } =
		Array.AsReadOnly(new[] { Event });
	public IReadOnlyCollection<string> EventKeys => SupportedEvents;
	internal static NotificationRecipientRefDto Recipient(Guid userId) => new(Selector, UserId: userId);
	internal async Task<List<NotificationRecipientRefDto>> RecipientsAsync(SchoolScheduleState state, SchoolScheduleNotice notice)
	{
		var result = new List<NotificationRecipientRefDto>();
		foreach (var person in (notice.People ?? state.AudienceFor(notice.Key)).DistinctBy(item => item.UserId))
		{
			if (person.UserId is not { } userId) continue;
			if (SchoolScheduleAccounts.Associations(person).Any() && !SchoolScheduleAccounts.Includes(person, userId, await accounts.GetCurrentLinksAsync(userId))) continue;
			result.Add(Recipient(userId));
		}
		return result;
	}

	public async Task<NotificationSourceSnapshot> LoadAsync(NotificationIntentContext context, CancellationToken cancellationToken)
	{
		if (tenant.Id != context.TenantId || context.EventKey != Event || context.SourceType != Source)
			return Missing(context.SourceRevision);
		var entry = await entries.FindAsync(context.SourceId, cancellationToken: cancellationToken);
		if (entry is not { Scheduled: true } || entry.TenantId != context.TenantId) return Missing(context.SourceRevision);
		var state = SchoolScheduleState.Read(entry);
		var notice = state.Notices.GetValueOrDefault(context.SourceRevision);
		if (notice is null || !notice.IsCurrent(context.CheckedAt ?? DateTimeOffset.UtcNow) || notice.Action == "Reminder" && (notice.Key is null || state.Occurrence(notice.Key)?.Start != notice.Start))
			return Missing(context.SourceRevision);
		var schoolName = tenant.Name ?? (await tenants.FindAsync(context.TenantId))?.Name;
		if (string.IsNullOrWhiteSpace(schoolName)) return Missing(context.SourceRevision);
		var recipients = await RecipientsAsync(state, notice);
		var link = SchoolScheduleInboxDelivery.Link(entry, notice);
		var variables = new Dictionary<string, NotificationVariableValueDto>
		{
			["school_name"] = new(NotificationVariableType.Text, schoolName),
			["schedule_title"] = new(NotificationVariableType.Text, notice.Title),
			["schedule_action"] = new(NotificationVariableType.Text, notice.Action),
			["schedule_start"] = new(NotificationVariableType.DateTime, notice.Start.ToString("O", CultureInfo.InvariantCulture))
		};
		return new NotificationSourceSnapshot(true, null, context.SourceRevision, link, variables, recipients, notice.DeliveryExpiry,
			[new(new NotificationSourceScopeDto(entry.AcademicYearId), recipients)])
			{ DeliveryLimits = new([Selector], notice.RuleChannels) };
	}

	private static NotificationSourceSnapshot Missing(string revision) => new(false, NotificationErrorCodes.SourceUnavailable, revision, null,
		new Dictionary<string, NotificationVariableValueDto>(), []);
}
