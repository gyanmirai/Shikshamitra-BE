using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Application.Communication;
using ShikshaMitra.Communication.Settings;
using ShikshaMitra.HR.Calendar.EventTypes;
using ShikshaMitra.Students.Portal;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;

namespace ShikshaMitra.Communication;

[Authorize, RemoteService(false)]
public class FamilySchoolScheduleAppService(IRepository<SchoolSchedule, Guid> schedules,
	IRepository<EventType, Guid> eventTypes, IRepository<IdentityUser, Guid> users, SchoolScheduleAccounts accounts,
	StudentPortalAccessService portal, ISchoolScheduleAppService schoolSchedules)
	: ApplicationService, IFamilySchoolScheduleAppService
{
	private Guid UserId => CurrentUser.Id ?? throw new AbpAuthorizationException();
	private DateTimeOffset Now => new(Clock.Now.ToUniversalTime());

	public async Task<FamilySchoolScheduleList> GetListAsync(Guid studentId, DateOnly from, DateOnly to)
	{
		if (from.Year < 1900 || to.Year > 9900 || to < from || to.DayNumber - from.DayNumber >= 93)
			throw SchoolScheduleRecurrence.Invalid("Select a calendar date range of up to 93 days.");
		var links = await RequireChildAsync(studentId);
		var user = UserId;
		var entries = await AsyncExecuter.ToListAsync((await schedules.GetQueryableAsync()).Where(entry =>
			entry.TenantId == CurrentTenant.Id && entry.Scheduled && entry.InviteeUserIds.Contains(user)));
		var rows = new List<FamilyOccurrence>();
		foreach (var entry in entries)
		{
			var state = SchoolScheduleState.Read(entry);
			var zone = SchoolScheduleRecurrence.GetZone(state.Form.TimeZone);
			// A moved occurrence may have a different display zone from the original series.
			var start = SchoolScheduleRecurrence.Offset(from.AddDays(-2).ToDateTime(TimeOnly.MinValue), zone);
			var end = SchoolScheduleRecurrence.Offset(to.AddDays(3).ToDateTime(TimeOnly.MinValue), zone);
			foreach (var (slot, cancelled) in state.CalendarDates(start, end, includeCancelled: true))
			{
				var occurrenceZone = SchoolScheduleRecurrence.GetZone(FormFor(state, slot.Key).TimeZone);
				var localStart = SchoolScheduleRecurrence.Offset(from.ToDateTime(TimeOnly.MinValue), occurrenceZone);
				var localEnd = SchoolScheduleRecurrence.Offset(to.AddDays(1).ToDateTime(TimeOnly.MinValue), occurrenceZone);
				if (slot.End <= localStart || slot.Start >= localEnd) continue;
				var invitation = FindInvitation(state, slot.Key, studentId, links);
				if (invitation is not null) rows.Add(new(entry, state, slot, cancelled, invitation));
			}
		}
		var categories = await GetCategoriesAsync(rows.Select(row => FormFor(row.State, row.Slot.Key)));
		var organizers = await GetOrganizersAsync(rows.Select(row => row.Entry.OrganizerId));
		return new FamilySchoolScheduleList(rows.OrderBy(row => row.Slot.Start).ThenBy(row => row.Entry.Id)
			.ThenBy(row => row.Slot.Key).Select(row => Map(row, studentId, links, categories, organizers)).ToList());
	}

	public async Task<FamilySchoolSchedulePage> GetPastAsync(Guid studentId, DateOnly before, int page, int pageSize)
	{
		if (before.Year < 1900 || before > DateOnly.FromDateTime(Now.UtcDateTime).AddDays(1) || page < 1 || pageSize is < 1 or > 50)
			throw SchoolScheduleRecurrence.Invalid("Select a valid history date and page size.");
		var links = await RequireChildAsync(studentId);
		var user = UserId;
		var entries = await AsyncExecuter.ToListAsync((await schedules.GetQueryableAsync()).Where(entry =>
			entry.TenantId == CurrentTenant.Id && entry.Scheduled && entry.InviteeUserIds.Contains(user)));
		var rows = new List<FamilyOccurrence>();
		var from = new DateTimeOffset(1899, 1, 1, 0, 0, 0, TimeSpan.Zero);
		var cutoff = before.ToDateTime(TimeOnly.MinValue);
		var to = new DateTimeOffset(cutoff, TimeSpan.Zero).AddDays(2);
		foreach (var entry in entries)
		{
			var state = SchoolScheduleState.Read(entry);
			foreach (var (slot, cancelled) in state.CalendarDates(from, to, includeCancelled: true))
			{
				var zone = SchoolScheduleRecurrence.GetZone(FormFor(state, slot.Key).TimeZone);
				if (TimeZoneInfo.ConvertTime(slot.End, zone).DateTime > cutoff) continue;
				var invitation = FindInvitation(state, slot.Key, studentId, links);
				if (invitation is not null) rows.Add(new(entry, state, slot, cancelled, invitation));
			}
		}
		var current = Math.Min(page, Math.Max(1, (int)Math.Ceiling(rows.Count / (double)pageSize)));
		var selected = rows.OrderByDescending(row => row.Slot.Start).ThenBy(row => row.Entry.Id)
			.ThenBy(row => row.Slot.Key).Skip((current - 1) * pageSize).Take(pageSize).ToList();
		var categories = await GetCategoriesAsync(selected.Select(row => FormFor(row.State, row.Slot.Key)));
		var organizers = await GetOrganizersAsync(selected.Select(row => row.Entry.OrganizerId));
		return new FamilySchoolSchedulePage(selected.Select(row => Map(row, studentId, links, categories, organizers)).ToList(),
			current, pageSize, rows.Count);
	}

	public async Task<FamilySchoolScheduleItem> GetAsync(Guid id, Guid studentId, string occurrenceKey)
	{
		var links = await RequireChildAsync(studentId);
		var row = await GetOccurrenceAsync(id, studentId, occurrenceKey, links);
		return Map(row, studentId, links, await GetCategoriesAsync([FormFor(row.State, row.Slot.Key)]), await GetOrganizersAsync([row.Entry.OrganizerId]));
	}

	public async Task<FamilySchoolScheduleItem> RespondAsync(Guid id, FamilySchoolScheduleResponse input)
	{
		var links = await RequireChildAsync(input.StudentId);
		if (!links.Contains((input.StudentId, "guardian"))) throw new AbpAuthorizationException();
		await LazyServiceProvider.LazyGetRequiredService<ICommunicationSettingsLock>()
			.AcquireAsync(CurrentTenant.Id!.Value, $"schedule-notice:{id:N}");
		var row = await GetOccurrenceAsync(id, input.StudentId, input.OccurrenceKey, links);
		if (!CanRespond(row, input.StudentId, links)) throw SchoolScheduleRecurrence.Invalid("This occurrence cannot receive a parent response.");
		if (input.Response is not ("Accepted" or "Declined")) throw SchoolScheduleRecurrence.Invalid("Choose Accept or Decline.");
		if (row.State.SetChildAnswer(row.Slot.Key, UserId, input.StudentId, input.Response))
		{
			row.State.Save(row.Entry);
			await schedules.UpdateAsync(row.Entry, autoSave: true);
		}
		return Map(row, input.StudentId, links, await GetCategoriesAsync([FormFor(row.State, row.Slot.Key)]), await GetOrganizersAsync([row.Entry.OrganizerId]));
	}

	public async Task<(SchoolScheduleAttachment Attachment, Stream Content)> DownloadAsync(Guid id, Guid attachmentId, Guid studentId, string occurrenceKey)
	{
		var links = await RequireChildAsync(studentId);
		var row = await GetOccurrenceAsync(id, studentId, occurrenceKey, links);
		if (row.Cancelled || row.State.Cancelled) throw new EntityNotFoundException(typeof(SchoolSchedule), id);
		return await schoolSchedules.DownloadAsync(id, attachmentId, occurrenceKey);
	}

	private async Task<HashSet<(Guid Student, string Type)>> RequireChildAsync(Guid studentId)
	{
		if (studentId == Guid.Empty || CurrentTenant.Id is null) throw new AbpAuthorizationException();
		// Match both the verified portal account and the current, enrolled student/guardian association.
		var verified = (await portal.GetMyStudentsAsync()).Where(item => item.StudentId == studentId)
			.Select(item => (item.StudentId, item.AccountType)).ToHashSet();
		var links = await accounts.GetCurrentLinksAsync(UserId);
		links.IntersectWith(verified);
		if (links.Count == 0) throw new AbpAuthorizationException();
		return links;
	}

	private async Task<FamilyOccurrence> GetOccurrenceAsync(Guid id, Guid studentId, string occurrenceKey,
		HashSet<(Guid Student, string Type)> links)
	{
		var entry = await schedules.FindAsync(id);
		if (entry is null || entry.TenantId != CurrentTenant.Id || !entry.Scheduled || !entry.InviteeUserIds.Contains(UserId))
			throw new EntityNotFoundException(typeof(SchoolSchedule), id);
		var state = SchoolScheduleState.Read(entry);
		var occurrence = state.CalendarOccurrence(occurrenceKey);
		var invitation = FindInvitation(state, occurrenceKey, studentId, links);
		if (occurrence is not { } selected || invitation is null) throw new EntityNotFoundException(typeof(SchoolSchedule), id);
		return new FamilyOccurrence(entry, state, selected.Slot, selected.Cancelled, invitation);
	}

	private SchoolScheduleInvitee? FindInvitation(SchoolScheduleState state, string key, Guid studentId,
		HashSet<(Guid Student, string Type)> links) => state.AudienceFor(key)
		.FirstOrDefault(item => SchoolScheduleAccounts.IncludesChild(item, UserId, studentId, links));

	private bool CanRespond(FamilyOccurrence row, Guid studentId, HashSet<(Guid Student, string Type)> links) =>
		!row.Cancelled && row.Slot.Start > Now && FormFor(row.State, row.Slot.Key).ResponseMode == "Rsvp" &&
		SchoolScheduleAccounts.IncludesChild(row.Invitation, UserId, studentId, links, "guardian");

	private static SchoolScheduleInput FormFor(SchoolScheduleState state, string key) =>
		state.Exceptions.GetValueOrDefault(key)?.Form ?? state.Form;

	private async Task<Dictionary<Guid, string>> GetCategoriesAsync(IEnumerable<SchoolScheduleInput> forms)
	{
		var ids = forms.Select(form => Guid.TryParse(form.Category, out var id) ? id : Guid.Empty)
			.Where(id => id != Guid.Empty).Distinct().ToArray();
		if (ids.Length == 0) return [];
		var categories = await AsyncExecuter.ToListAsync((await eventTypes.GetQueryableAsync())
			.Where(item => item.TenantId == CurrentTenant.Id && Enumerable.Contains(ids, item.Id))
			.Select(item => new { item.Id, item.Name }));
		return categories.ToDictionary(item => item.Id, item => item.Name);
	}

	private async Task<Dictionary<Guid, string>> GetOrganizersAsync(IEnumerable<Guid> organizerIds)
	{
		var ids = organizerIds.Distinct().ToArray();
		if (ids.Length == 0) return [];
		var names = await AsyncExecuter.ToListAsync((await users.GetQueryableAsync()).Where(item =>
			item.TenantId == CurrentTenant.Id && Enumerable.Contains(ids, item.Id))
			.Select(item => new { item.Id, item.Name, item.Surname }));
		return names.ToDictionary(item => item.Id, item => $"{item.Name} {item.Surname}".Trim());
	}

	private FamilySchoolScheduleItem Map(FamilyOccurrence row, Guid studentId,
		HashSet<(Guid Student, string Type)> links, Dictionary<Guid, string> categories, Dictionary<Guid, string> organizers)
	{
		var form = FormFor(row.State, row.Slot.Key);
		var category = Guid.TryParse(form.Category, out var categoryId) ? categories.GetValueOrDefault(categoryId) : null;
		var now = Now;
		var status = row.Cancelled ? "Cancelled" : row.Slot.End <= now ? "Past" : row.Slot.Start <= now ? "Ongoing" : "Upcoming";
		var guardian = SchoolScheduleAccounts.IncludesChild(row.Invitation, UserId, studentId, links, "guardian");
		var response = guardian && form.ResponseMode == "Rsvp" ? row.State.ChildAnswerFor(row.Slot.Key, row.Invitation, studentId)?.Response ?? "Pending" : null;
		var hideDetails = row.Cancelled || row.State.Cancelled;
		var attachments = hideDetails ? [] : form.Attachments.Concat(row.State.ResourceFiles.GetValueOrDefault(row.Slot.Key) ?? [])
			.DistinctBy(file => file.Id).Select(file => new FamilySchoolScheduleAttachment(file.Id, file.Name, file.ContentType, file.Size)).ToList();
		var zone = SchoolScheduleRecurrence.GetZone(form.TimeZone);
		return new FamilySchoolScheduleItem(row.Entry.Id, row.Slot.Key, form.Title, form.Kind, category, row.Slot.Start, row.Slot.End,
			form.LocationMode == "Online" ? "Online" : form.Venue, hideDetails ? null : PlainText(form.Description),
			status, response, CanRespond(row, studentId, links), form.AllDay, form.TimeZone, form.ResponseMode,
			hideDetails ? null : PlainText(form.Agenda), hideDetails ? null : PlainText(form.Programme), hideDetails ? null : form.JoinLink,
			organizers.GetValueOrDefault(row.Entry.OrganizerId), attachments, hideDetails ? null : PlainText(row.State.Resources.GetValueOrDefault(row.Slot.Key)),
			TimeZoneInfo.ConvertTime(row.Slot.Start, zone).ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture),
			TimeZoneInfo.ConvertTime(row.Slot.End, zone).ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture));
	}

	private static string? PlainText(string? text) => text is null ? null : AnnouncementFormatRenderer.PlainMessage(text);

	private sealed record FamilyOccurrence(SchoolSchedule Entry, SchoolScheduleState State, SchoolScheduleSlot Slot,
		bool Cancelled, SchoolScheduleInvitee Invitation);
}
