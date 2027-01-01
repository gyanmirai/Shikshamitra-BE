using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Application.Communication;
using ShikshaMitra.Communication.Notifications;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Guids;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Communication;

public sealed class SchoolScheduleInboxDelivery(SchoolScheduleAccounts accounts, ConfiguredCommunicationChannels channels,
	IRepository<NotificationInboxItem, Guid> inbox, ICurrentTenant tenant, IGuidGenerator guids,
	IAsyncQueryableExecuter queries, INotificationPersonalWriteLock writeLock) : ITransientDependency
{
	internal async Task DeliverAsync(SchoolSchedule entry, SchoolScheduleState state, SchoolScheduleNotice notice, string revision)
	{
		var attempts = notice.DirectDeliveries?.Where(row => row.Channel == CommunicationChannelType.InApp && row.Status == "Sending").ToList();
		void Finish(HashSet<Guid> delivered)
		{
			foreach (var attempt in attempts ?? [])
			{
				if (attempt.Person.UserId is Guid userId && delivered.Contains(userId))
					attempt.Complete("Sent", null, DateTimeOffset.UtcNow);
				else attempt.Complete("Failed", "No eligible In-App account or channel is unavailable.");
			}
		}
		if (tenant.Id is not Guid tenantId || entry.TenantId != tenantId ||
			!(await channels.ReadAsync()).Contains(CommunicationChannelType.InApp)) { Finish([]); return; }

		var people = notice.People ?? state.AudienceFor(notice.Key);
		var active = await accounts.GetActiveInboxAccountsAsync(people);
		if (active.Count == 0) { Finish([]); return; }

		var logicalKey = $"school-schedule:{revision}";
		await writeLock.AcquireAsync([logicalKey], CancellationToken.None);
		var delivered = (await queries.ToListAsync((await inbox.GetQueryableAsync())
			.Where(item => item.TenantId == tenantId && item.LogicalKey == logicalKey)
			.Select(item => item.UserId))).ToHashSet();

		foreach (var candidate in people)
		{
			if (candidate.UserId is not { } userId || delivered.Contains(userId) ||
				!active.TryGetValue(userId, out var verified)) continue;
			var person = candidate;
			var associations = SchoolScheduleAccounts.Associations(person).ToList();
			if (associations.Count > 0)
			{
				if (!verified) continue;
				var links = await accounts.GetCurrentLinksAsync(userId);
				var child = associations.FirstOrDefault(link => link.StudentId == person.PortalStudentId &&
					link.AccountType == person.PortalAccountType && links.Contains((link.StudentId, link.AccountType)))
					?? associations.FirstOrDefault(link => links.Contains((link.StudentId, link.AccountType)));
				if (child is null) continue;
				if (child.StudentId != person.PortalStudentId || child.AccountType != person.PortalAccountType)
					person = person with { PortalStudentId = child.StudentId, PortalAccountType = child.AccountType, Personalization = null };
			}

			var (title, body) = Render(notice, person, Link(entry, notice));
			await inbox.InsertAsync(NotificationInboxItem.ForSchoolSchedule(guids.Create(), tenantId, userId, entry.Id,
				revision, title, body, Link(entry, notice), person.PortalStudentId, person.PortalAccountType));
			delivered.Add(userId);
		}
		Finish(delivered);
	}

	internal static string Link(SchoolSchedule entry, SchoolScheduleNotice notice) =>
		notice.Action == "Cancelled" ? "/school-schedule" : $"/school-schedule?scheduleId={entry.Id:D}" +
			(notice.Key is null ? string.Empty : $"&occurrence={notice.Key}");

	internal static string TemplateMessage(SchoolScheduleInput form)
	{
		var description = AnnouncementFormatRenderer.PlainMessage(form.Description ?? string.Empty);
		var additional = form.Kind == "Meeting" ? form.Agenda : form.Programme;
		if (string.IsNullOrWhiteSpace(additional)) return description;
		var heading = form.Kind == "Meeting" ? "Agenda" : "Programme and arrival information";
		return string.Join("\n\n", new[] { description, heading, additional }.Where(part => !string.IsNullOrWhiteSpace(part)));
	}

	internal static AnnouncementFormatPreviewDto Preview(SchoolScheduleInput form, SchoolScheduleSlot? slot,
		string? name = null, bool requireContent = false, CommunicationChannelType channel = CommunicationChannelType.InApp) =>
		AnnouncementFormatRenderer.Render(channel, channel == CommunicationChannelType.Email ? form.EmailFormat : form.InboxFormat,
			new(form.Title, TemplateMessage(form), !string.IsNullOrWhiteSpace(form.JoinLink) ? form.JoinLink :
				channel == CommunicationChannelType.InApp ? "/school-schedule" : null,
				slot?.Start, slot?.End.AddDays(form.AllDay ? -1 : 0),
				name, SchoolScheduleRecurrence.GetZone(form.TimeZone),
				Personalization: AnnouncementFormatRenderer.ValidationFields, HasDocuments: form.Attachments.Count > 0), preview: !requireContent, requireContent);

	internal static AnnouncementFormatValues FormatValues(SchoolScheduleNotice notice, SchoolScheduleInvitee person)
	{
		var recipientType = person.PortalAccountType switch
		{
			"student" => "Student",
			"guardian" => "ParentGuardian",
			_ => "Employee"
		};
		return new(notice.Title, notice.Message ?? string.Empty, notice.ActionLink, notice.Start, notice.End,
			person.Name, SchoolScheduleRecurrence.GetZone(notice.TimeZone ?? "Asia/Kolkata"), recipientType,
			person.PortalStudentId ?? person.Id, person.Personalization, DocumentLinks: notice.DocumentLinks,
			Recipient: RecipientPresentation.For(person));
	}

	internal static (string Title, string Body) Render(SchoolScheduleNotice notice, SchoolScheduleInvitee person,
		string? scheduleLink = null)
	{
		if (notice.InboxFormat is not null)
		{
			var values = FormatValues(notice, person);
			if (string.IsNullOrWhiteSpace(values.Link)) values = values with { Link = scheduleLink };
			var result = AnnouncementFormatRenderer.Render(CommunicationChannelType.InApp, notice.InboxFormat,
				values, false, true);
			if (result.Errors.Count == 0 && result.Subject is { } title) return (title, result.Body);
		}
		return (notice.Title, Body(notice));
	}

	internal static string Body(SchoolScheduleNotice notice)
	{
		var kind = notice.Kind == "Event" ? "event" : "meeting";
		var date = notice.Start.ToString("d MMM yyyy, HH:mm", CultureInfo.InvariantCulture);
		var summary = notice.Action switch
		{
			"Cancelled" => $"The {kind} on {date} was cancelled.",
			"Updated" => $"The {kind} was updated. It starts on {date}.",
			"Reminder" => $"The {kind} starts on {date}.",
			_ => $"You are invited to a {kind} on {date}."
		};
		if (string.IsNullOrWhiteSpace(notice.Message)) return summary;
		var body = summary + "\n\n" + notice.Message;
		var length = NotificationInboxItem.MaximumBodyLength;
		if (body.Length <= length) return body;
		if (char.IsHighSurrogate(body[length - 1])) length--;
		return body[..length];
	}
}
