using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Communication.Notifications;
using Volo.Abp;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;

namespace ShikshaMitra.Communication;

internal sealed record SchoolScheduleNotice(string Action, string Title, string? Key, DateTimeOffset Start,
	DateTimeOffset Due, DateTimeOffset Expires, List<SchoolScheduleInvitee>? People, CommunicationChannelType[] Channels);

public sealed record SchoolScheduleDeliveryArgs(Guid TenantId, Guid ScheduleId, string Revision);
public sealed record SchoolScheduleNoticeBatchArgs(Guid TenantId, Guid ScheduleId, List<string> Revisions);

[RemoteService(false)]
public sealed class SchoolScheduleNotifications(IBackgroundJobManager jobs) : ITransientDependency
{
	internal async Task QueueAsync(SchoolSchedule entry, SchoolScheduleState state, SchoolScheduleInput form,
		IReadOnlyCollection<SchoolScheduleInvitee> invitees, IReadOnlyList<SchoolScheduleSlot> dates,
		string action, DateTimeOffset now, string? occurrenceKey = null)
	{
		var people = invitees.Where(item => item.UserId.HasValue).DistinctBy(item => item.UserId).ToList();
		if (entry.TenantId is not { } tenantId || dates.Count == 0 || people.Count == 0 || form.Channels.Count == 0) return;
		var channels = form.Channels.Distinct().ToArray();
		var revisions = new List<string>();
		var primary = dates[0];
		var notificationTitle = form.Private ? $"Private {form.Kind.ToLowerInvariant()}" : form.Title;
		Add(new(action, notificationTitle, occurrenceKey, primary.Start, now, action == "Cancelled" ? now.AddDays(7) : dates[^1].End, people, channels));
		if (action != "Cancelled") foreach (var date in dates)
		{
			foreach (var reminder in form.Reminders)
			{
				var due = date.Start.AddMinutes(-reminder);
				if (due > now) Add(new("Reminder", notificationTitle, date.Key, date.Start, due, date.Start, null, channels));
			}
		}
		await jobs.EnqueueAsync(new SchoolScheduleNoticeBatchArgs(tenantId, entry.Id, revisions));

		void Add(SchoolScheduleNotice notice)
		{
			var revision = Guid.NewGuid().ToString("N");
			state.Notices[revision] = notice;
			revisions.Add(revision);
		}
	}

	internal static void Supersede(SchoolScheduleState state, string? key, bool following, DateTimeOffset now)
	{
		foreach (var item in state.Notices.Where(item => item.Value.Expires <= now || item.Value.Action != "Cancelled" &&
			(key is null || item.Value.Key == key || following && string.CompareOrdinal(item.Value.Key, key) >= 0)).ToArray())
			state.Notices.Remove(item.Key);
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
			if (!notices.TryGetValue(revision, out var notice) || notice.Expires <= now) continue;
			await jobs.EnqueueAsync(new SchoolScheduleDeliveryArgs(args.TenantId, args.ScheduleId, revision),
				delay: notice.Due > now ? notice.Due - now : null);
		}
		await uow.CompleteAsync();
	}
}

public sealed class SchoolScheduleDeliveryJob(IRepository<SchoolSchedule, Guid> entries, ICurrentTenant tenant,
	IUnitOfWorkManager units, INotificationIntentWriter writer, SchoolScheduleNotificationSource source) : AsyncBackgroundJob<SchoolScheduleDeliveryArgs>, ITransientDependency
{
	public override async Task ExecuteAsync(SchoolScheduleDeliveryArgs args)
	{
		using var school = tenant.Change(args.TenantId);
		using var uow = units.Begin(new AbpUnitOfWorkOptions { IsTransactional = true }, requiresNew: true);
		var entry = await entries.FindAsync(args.ScheduleId);
		if (entry is not { Scheduled: true } || entry.TenantId != args.TenantId) return;
		var state = SchoolScheduleState.Read(entry);
		var notice = state.Notices.GetValueOrDefault(args.Revision);
		if (notice is null || notice.Expires <= DateTimeOffset.UtcNow) return;
		var recipients = await source.RecipientsAsync(state, notice);
		if (recipients.Count == 0) return;
		await writer.WriteAsync(new NotificationEventInput(SchoolScheduleNotificationSource.Event, SchoolScheduleNotificationSource.Source,
			entry.Id, args.Revision, notice.Due, recipients,
			entry.OrganizerId, ExpiresAt: notice.Expires), CancellationToken.None);
		await uow.CompleteAsync();
	}
}

[RemoteService(false), ExposeServices(typeof(INotificationSourceAdapter), typeof(SchoolScheduleNotificationSource))]
public sealed class SchoolScheduleNotificationSource(IRepository<SchoolSchedule, Guid> entries, ICurrentTenant tenant, SchoolScheduleAccounts accounts)
	: INotificationSourceAdapter, ITransientDependency
{
	internal const string Event = "Academic.SchoolSchedule.Notice";
	internal const string Source = "Academic.SchoolSchedule";
	private const string Selector = "ScheduleInvitee";
	internal static readonly NotificationEventDefinition Definition = new(Event, "Calendar", Source, Source, 1,
		NotificationTriggerType.Change, NotificationDeliveryProfile.Routine, [Selector],
		[CommunicationChannelType.InApp, CommunicationChannelType.Email, CommunicationChannelType.Sms, CommunicationChannelType.WhatsApp],
		[new("schedule_title", NotificationVariableType.Text, true, NotificationVariableSensitivity.Personal),
		 new("schedule_action", NotificationVariableType.Text, true, NotificationVariableSensitivity.Public),
		 new("schedule_start", NotificationVariableType.DateTime, true, NotificationVariableSensitivity.Personal)], ["schedule"]);

	public IReadOnlyCollection<string> EventKeys { get; } = [Event];
	internal static NotificationRecipientRefDto Recipient(Guid userId) => new(Selector, UserId: userId);
	internal async Task<List<NotificationRecipientRefDto>> RecipientsAsync(SchoolScheduleState state, SchoolScheduleNotice notice)
	{
		var result = new List<NotificationRecipientRefDto>();
		foreach (var person in (notice.People ?? state.AudienceFor(notice.Key)).DistinctBy(item => item.UserId))
		{
			if (person.UserId is not { } userId) continue;
			if (person.PortalStudentId is not null && !SchoolScheduleAccounts.Includes(person, userId, await accounts.GetCurrentLinksAsync(userId))) continue;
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
		if (notice is null || notice.Action == "Reminder" && (notice.Key is null || state.Occurrence(notice.Key)?.Start != notice.Start))
			return Missing(context.SourceRevision);
		var recipients = await RecipientsAsync(state, notice);
		var link = notice.Action == "Cancelled" ? "/school-schedule" : $"/school-schedule?scheduleId={entry.Id:D}" +
			(notice.Key is null ? string.Empty : $"&occurrence={notice.Key}");
		var variables = new Dictionary<string, NotificationVariableValueDto>
		{
			["schedule_title"] = new(NotificationVariableType.Text, notice.Title),
			["schedule_action"] = new(NotificationVariableType.Text, notice.Action),
			["schedule_start"] = new(NotificationVariableType.DateTime, notice.Start.ToString("O", CultureInfo.InvariantCulture))
		};
		return new NotificationSourceSnapshot(true, null, context.SourceRevision, link, variables, recipients, notice.Expires,
			[new(new NotificationSourceScopeDto(entry.AcademicYearId), recipients)])
			{ DeliveryLimits = new([Selector], notice.Channels) };
	}

	private static NotificationSourceSnapshot Missing(string revision) => new(false, NotificationErrorCodes.SourceUnavailable, revision, null,
		new Dictionary<string, NotificationVariableValueDto>(), []);
}
