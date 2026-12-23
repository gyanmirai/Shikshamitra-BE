using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Application.Communication;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Communication.Settings;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Groups;
using ShikshaMitra.HR.Calendar.EventTypes;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.TenantSettings.AcademicYears;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp;
using Volo.Abp.Authorization;
using Volo.Abp.Content;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.Uow;

namespace ShikshaMitra.Communication;

[Authorize, RemoteService(false)]
public class SchoolScheduleAppService(IRepository<SchoolSchedule, Guid> schedules, IRepository<CommunicationCampaign, Guid> campaigns, IRepository<EventType, Guid> eventTypes,
	IAcademicYearRepository academicYears, IUserScopeService scopes, ICommunicationAudienceResolver audience,
	SchoolScheduleRooms roomBookings, SchoolScheduleNotifications notices, SchoolScheduleAccounts accounts,
	SchoolScheduleFiles files, ICommunicationSettingsLock settingsLock) : ApplicationService, ISchoolScheduleAppService
{
	private Guid UserId => CurrentUser.Id ?? throw new AbpAuthorizationException();
	private DateTimeOffset Now => new(Clock.Now.ToUniversalTime());

	public async Task<bool> CanManageAsync(Guid academicYearId)
	{
		if (!await HasManagePermissionAsync()) return false;
		var year = await academicYears.FindAsync(academicYearId);
		if (year is null || year.TenantId != CurrentTenant.Id) return false;
		var scope = await scopes.GetUserScopeAsync(UserId);
		return scope.HasTenantWideScope() || scope.AcademicYearIds.Contains(academicYearId);
	}

	public async Task<List<SchoolScheduleCategoryDto>> GetCategoriesAsync(Guid academicYearId, string kind)
	{
		await RequireManageAsync(academicYearId);
		if (kind is not ("Meeting" or "Event")) throw SchoolScheduleRecurrence.Invalid("Choose Meeting or Event.");
		var isMeeting = kind == "Meeting";
		return await AsyncExecuter.ToListAsync((await eventTypes.GetQueryableAsync())
			.Where(item => item.TenantId == CurrentTenant.Id && item.IsActive && item.IsMeeting == isMeeting)
			.OrderBy(item => item.Name).Select(item => new SchoolScheduleCategoryDto(item.Id, item.Name, item.IsDefault)));
	}

	public async Task<List<CommunicationGroupAudienceDto>> FindStaffAsync(Guid academicYearId, string? search)
	{
		var scope = await RequireManageAsync(academicYearId);
		if (string.IsNullOrWhiteSpace(search) || search.Trim().Length is < 2 or > 80) return [];
		var allowed = await StaffIdsAsync(academicYearId, scope);
		var needle = search.Trim().ToUpperInvariant();
		var users = LazyServiceProvider.LazyGetRequiredService<IRepository<IdentityUser, Guid>>();
		return await AsyncExecuter.ToListAsync((await users.GetQueryableAsync())
			.Where(item => item.TenantId == CurrentTenant.Id && item.IsActive && Enumerable.Contains(allowed, item.Id) &&
				((item.Name ?? "") + " " + (item.Surname ?? "") + " " + item.UserName).ToUpper().Contains(needle))
			.OrderBy(item => item.Name).ThenBy(item => item.Surname).ThenBy(item => item.Id).Take(20)
			.Select(item => new CommunicationGroupAudienceDto(item.Id, ((item.Name ?? "") + " " + (item.Surname ?? "")).Trim())));
	}

	public async Task<SchoolScheduleWorkspaceResult> GetListAsync(Guid academicYearId, int skipCount = 0, int maxResultCount = 10,
		string? status = null, string? search = null, string? sort = null, bool descending = false,
		AcademicAudienceFilter? academicScope = null, string? columnFilters = null)
	{
		var user = UserId;
		var canManage = await CanManageAsync(academicYearId);
		var query = (await schedules.GetQueryableAsync()).Where(entry => entry.TenantId == CurrentTenant.Id && entry.AcademicYearId == academicYearId &&
			((canManage && (entry.OrganizerId == user || entry.CoOrganizerIds.Contains(user))) || (entry.Scheduled && entry.InviteeUserIds.Contains(user))));
		if (status is not (null or "All" or "Draft" or "Scheduled" or "Sending" or "Ongoing" or "Failed" or "Completed" or "Cancelled") || search?.Length > 120)
			throw SchoolScheduleRecurrence.Invalid("Choose a valid status or shorten the search.");
		var audienceScope = academicScope is { IsActive: true }
			? await LazyServiceProvider.LazyGetRequiredService<AcademicAudienceScopeReader>()
				.LoadAsync(academicYearId, academicScope)
			: null;
		var entries = await AsyncExecuter.ToListAsync(query.OrderByDescending(item => item.CreatedAt).ThenBy(item => item.Id));
		var scheduleIds = entries.Select(item => item.Id).ToArray();
		var deliveries = scheduleIds.Length == 0 ? [] : await AsyncExecuter.ToListAsync((await campaigns.GetQueryableAsync())
			.Where(item => item.TenantId == CurrentTenant.Id && item.CampaignType == NotificationCampaignTypes.Academic &&
				item.SourceEntityType == "Academic.SchoolSchedule" && item.SourceEntityId.HasValue && Enumerable.Contains(scheduleIds, item.SourceEntityId.Value)));
		var portalLinks = entries.Any(entry => !canManage || !IsOrganizer(entry, user)) ? await accounts.GetCurrentLinksAsync(user) : [];
		var now = Now;
		var audienceGroups = new Dictionary<Guid, List<Guid>>();
		var rows = entries.Select(entry =>
		{
			var state = SchoolScheduleState.Read(entry);
			var managed = canManage && IsOrganizer(entry, user);
			var dates = VisibleDates(state, user, managed, now, portalLinks).ToList();
			var cancelled = state.Cancelled || (dates.Count == 0 && state.AllOccurrencesCancelled());
			if (!managed && dates.Count == 0 && (!cancelled || !state.Invitees.Any(item => SchoolScheduleAccounts.Includes(item, user, portalLinks)))) return null;
			var date = dates.FirstOrDefault(slot => slot.End > now) ?? dates.LastOrDefault();
			var form = FormFor(state, date?.Key);
			if (!MatchesAcademicScope(audienceScope, form, state.AudienceFor(date?.Key), managed, user, portalLinks)) return null;
			if (managed && form.GroupIds.Count > 0) audienceGroups[entry.Id] = form.GroupIds;
			var delivery = deliveries.Where(item => item.SourceEntityId == entry.Id).ToList();
			return new SchoolScheduleListItem(entry.Id, form.Kind, form.Title, GetStatus(entry, cancelled, date, now, delivery), date,
				state.Form.Repeat is not null, managed, managed ? entry.Version : string.Empty,
				managed && entry.Scheduled ? state.AudienceFor(date?.Key).Count : null,
				form.LocationMode == "Online" ? "Online" : form.Venue, form.TimeZone, form.AllDay);
		}).OfType<SchoolScheduleListItem>().ToList();
		if (audienceGroups.Count > 0)
		{
			var names = await GroupNamesAsync(academicYearId, audienceGroups.Values.SelectMany(value => value));
			rows = rows.Select(row => audienceGroups.TryGetValue(row.Id, out var groupIds)
				? row with { GroupNames = groupIds.Select(id => names.GetValueOrDefault(id, "Unavailable group")).Distinct().ToList() }
				: row).ToList();
		}
		var filters = CommunicationColumnFilter.Read(columnFilters, "title", "kind", "audience", "start", "end", "location", "state");
		if (filters.Length > 0)
			rows = rows.Where(row => filters.All(group => group.Any(filter => MatchesFilter(row, filter)))).ToList();
		if (!string.IsNullOrWhiteSpace(search))
		{
			var term = search.Trim();
			rows = rows.Where(item => item.Title.Contains(term, StringComparison.OrdinalIgnoreCase) ||
				item.Kind.Contains(term, StringComparison.OrdinalIgnoreCase) || item.Location?.Contains(term, StringComparison.OrdinalIgnoreCase) == true).ToList();
		}
		var counts = rows.GroupBy(item => item.State).ToDictionary(group => group.Key, group => group.Count());
		counts["All"] = rows.Count;
		var matching = status is null or "All" ? rows : rows.Where(item => item.State == status).ToList();
		IEnumerable<SchoolScheduleListItem> sorted = sort switch
		{
			"title" => Order(matching, item => item.Title, descending),
			"kind" => Order(matching, item => item.Kind, descending),
			"start" => Order(matching, item => item.Date?.Start, descending),
			"end" => Order(matching, item => item.Date?.End, descending),
			"state" => Order(matching, item => item.State, descending),
			"invitees" => Order(matching, item => item.Invitees, descending),
			"audience" => Order(matching, AudienceDescription, descending),
			"location" => Order(matching, item => item.Location, descending),
			_ => matching
		};
		return new SchoolScheduleWorkspaceResult(sorted.Skip(Math.Max(0, skipCount)).Take(Math.Clamp(maxResultCount, 1, 100)).ToList(), matching.Count, counts);
	}

	private static IOrderedEnumerable<SchoolScheduleListItem> Order<T>(IEnumerable<SchoolScheduleListItem> rows,
		Func<SchoolScheduleListItem, T> field, bool descending) => descending ? rows.OrderByDescending(field) : rows.OrderBy(field);

	public async Task<SchoolScheduleDetail> GetAsync(Guid id, string? occurrenceKey = null)
	{
		var entry = await GetEntryAsync(id);
		var managed = IsOrganizer(entry, UserId) && await CanManageAsync(entry.AcademicYearId);
		return ToDetail(entry, SchoolScheduleState.Read(entry), managed, occurrenceKey, managed ? [] : await accounts.GetCurrentLinksAsync(UserId));
	}

	public async Task<SchoolScheduleDeliverySummary> GetDeliverySummaryAsync(Guid id)
	{
		var entry = await GetEntryAsync(id);
		if (!await CanManageAsync(entry.AcademicYearId) || !IsOrganizer(entry, UserId)) throw new AbpAuthorizationException();
		var operations = await AsyncExecuter.ToListAsync((await campaigns.GetQueryableAsync()).Where(item =>
			item.TenantId == CurrentTenant.Id && item.CampaignType == NotificationCampaignTypes.Academic &&
			item.SourceEntityType == "Academic.SchoolSchedule" && item.SourceEntityId == id).Select(item => item.Id));
		var dispatches = operations.Count == 0 ? [] : await AsyncExecuter.ToListAsync(
			(await LazyServiceProvider.LazyGetRequiredService<IRepository<NotificationDispatch, Guid>>().GetQueryableAsync())
			.Where(item => item.TenantId == CurrentTenant.Id && item.CampaignId.HasValue && Enumerable.Contains(operations, item.CampaignId.Value)));
		var channelCounts = dispatches.GroupBy(item => item.Channel).Select(group => new SchoolScheduleChannelDeliveryCount(
			group.Key,
			group.Where(item => item.Status is NotificationDispatchState.ProviderAccepted or NotificationDispatchState.Delivered or NotificationDispatchState.Read)
				.Select(item => item.DestinationFingerprint).Distinct().Count(),
			group.Where(item => item.Status is NotificationDispatchState.Failed or NotificationDispatchState.Skipped or NotificationDispatchState.UnknownAcceptance)
				.Select(item => item.DestinationFingerprint).Distinct().Count(),
			group.Where(item => item.Status is NotificationDispatchState.Pending or NotificationDispatchState.Processing)
				.Select(item => item.DestinationFingerprint).Distinct().Count())).ToList();
		var inbox = LazyServiceProvider.LazyGetRequiredService<IRepository<NotificationInboxItem, Guid>>();
		var inboxRows = await AsyncExecuter.ToListAsync((await inbox.GetQueryableAsync()).Where(item =>
			item.TenantId == CurrentTenant.Id && item.SourceType == NotificationInboxItem.SchoolScheduleSource && item.SourceId == id)
			.Select(item => new { item.UserId, item.ReadAt, item.AcknowledgedAt }));
		return new SchoolScheduleDeliverySummary(SchoolScheduleState.Read(entry).Invitees.Count,
			inboxRows.Where(item => item.ReadAt.HasValue).Select(item => item.UserId).Distinct().Count(),
			inboxRows.Where(item => item.AcknowledgedAt.HasValue).Select(item => item.UserId).Distinct().Count(), channelCounts);
	}

	public async Task<List<SchoolScheduleCalendarItem>> GetCalendarAsync(Guid academicYearId, DateTimeOffset from, DateTimeOffset to,
		string? status = null, AcademicAudienceFilter? academicScope = null)
	{
		if (from.Year < 1900 || to.Year > 9900 || to <= from || to - from > TimeSpan.FromDays(93))
			throw SchoolScheduleRecurrence.Invalid("Select a calendar date range of up to 93 days.");
		if (status is not (null or "All" or "Draft" or "Scheduled" or "Sending" or "Ongoing" or "Failed" or "Completed" or "Cancelled"))
			throw SchoolScheduleRecurrence.Invalid("Choose a valid status.");
		var canManage = await CanManageAsync(academicYearId);
		var user = UserId;
		var includeDrafts = status is "All" or "Draft";
		var includeScheduled = status != "Draft";
		var includeCancelled = status is "All" or "Cancelled";
		var entries = await AsyncExecuter.ToListAsync((await schedules.GetQueryableAsync()).Where(entry =>
			entry.TenantId == CurrentTenant.Id && entry.AcademicYearId == academicYearId &&
			((includeScheduled && entry.Scheduled) || (includeDrafts && !entry.Scheduled)) &&
			((canManage && (entry.OrganizerId == user || entry.CoOrganizerIds.Contains(user))) || (entry.Scheduled && entry.InviteeUserIds.Contains(user)))));
		var scheduleIds = entries.Select(item => item.Id).ToArray();
		var deliveries = scheduleIds.Length == 0 ? [] : await AsyncExecuter.ToListAsync((await campaigns.GetQueryableAsync())
			.Where(item => item.TenantId == CurrentTenant.Id && item.CampaignType == NotificationCampaignTypes.Academic &&
				item.SourceEntityType == "Academic.SchoolSchedule" && item.SourceEntityId.HasValue && Enumerable.Contains(scheduleIds, item.SourceEntityId.Value)));
		var audienceScope = academicScope is { IsActive: true }
			? await LazyServiceProvider.LazyGetRequiredService<AcademicAudienceScopeReader>().LoadAsync(academicYearId, academicScope)
			: null;
		var result = new List<SchoolScheduleCalendarItem>();
		var audienceGroups = new Dictionary<(Guid Id, string Key), List<Guid>>();
		var portalLinks = entries.Any(entry => !canManage || !IsOrganizer(entry, user)) ? await accounts.GetCurrentLinksAsync(user) : [];
		var year = entries.Any(entry => !entry.Scheduled) ? await academicYears.FindAsync(academicYearId) : null;
		var now = Now;
		foreach (var entry in entries)
		{
			var state = SchoolScheduleState.Read(entry);
			if (!HasCalendarDates(entry, state.Form)) continue;
			var managed = canManage && IsOrganizer(entry, user);
			foreach (var (slot, cancelled) in state.CalendarDates(from, to, includeCancelled, entry.Scheduled ? null : year?.EndDate))
			{
				var occurrenceState = GetStatus(entry, cancelled, slot, now, deliveries.Where(item => item.SourceEntityId == entry.Id).ToList());
				if (status is not (null or "All") && occurrenceState != status) continue;
				var invitees = state.AudienceFor(slot.Key);
				if (!managed && !invitees.Any(item => SchoolScheduleAccounts.Includes(item, user, portalLinks))) continue;
				var form = FormFor(state, slot.Key);
				if (!MatchesAcademicScope(audienceScope, form, invitees, managed, user, portalLinks)) continue;
				if (managed && form.GroupIds.Count > 0) audienceGroups[(entry.Id, slot.Key)] = form.GroupIds;
				result.Add(new SchoolScheduleCalendarItem(entry.Id, form.Title, form.Kind, form.AllDay, slot,
					occurrenceState, state.Form.Repeat is not null, managed, managed ? entry.Version : string.Empty,
					managed && entry.Scheduled ? invitees.Count : null, form.LocationMode == "Online" ? "Online" : form.Venue, form.TimeZone));
			}
		}
		if (audienceGroups.Count > 0)
		{
			var names = await GroupNamesAsync(academicYearId, audienceGroups.Values.SelectMany(value => value));
			result = result.Select(item => audienceGroups.TryGetValue((item.Id, item.Date.Key), out var groupIds)
				? item with { GroupNames = groupIds.Select(id => names.GetValueOrDefault(id, "Unavailable group")).Distinct().ToList() }
				: item).ToList();
		}
		return result.OrderBy(item => item.Date.Start).ThenBy(item => item.Id).ThenBy(item => item.Date.Key).ToList();
	}

	private static bool HasCalendarDates(SchoolSchedule entry, SchoolScheduleInput form)
	{
		if (form.StartLocal is null || form.EndLocal is null) return false;
		if (entry.Scheduled) return true;
		// A draft may contain an incomplete recurrence. It stays accessible through the list.
		try { SchoolScheduleRecurrence.Validate(form); }
		catch (BusinessException) { return false; }
		return true;
	}

	private static bool MatchesAcademicScope(AcademicAudienceScope? scope, SchoolScheduleInput form, List<SchoolScheduleInvitee> invitees,
		bool managed, Guid user, HashSet<(Guid Student, string Type)> portalLinks) => scope is null || (managed
		? (form.AutoGroup != null && scope.MatchesAutoAudience(form.AutoGroup))
			|| form.GroupIds.Any(scope.GroupIds.Contains)
			|| form.People.Any(person => person.Kind != "Staff" && scope.StudentIds.Contains(person.Id))
			|| invitees.Any(scope.MatchesInvitee)
		: invitees.Any(item => SchoolScheduleAccounts.Includes(item, user, portalLinks) && scope.MatchesInvitee(item)));

	private async Task<Dictionary<Guid, string>> GroupNamesAsync(Guid academicYearId, IEnumerable<Guid> groupIds)
	{
		var ids = groupIds.Distinct().ToArray();
		var repository = LazyServiceProvider.LazyGetRequiredService<IGroupRepository>();
		return (await AsyncExecuter.ToListAsync((await repository.GetQueryableAsync())
			.Where(group => group.TenantId == CurrentTenant.Id && group.AcademicYearId == academicYearId &&
				Enumerable.Contains(ids, group.Id)).Select(group => new { group.Id, group.Name })))
			.ToDictionary(group => group.Id, group => group.Name);
	}

	public async Task<SchoolSchedulePreview> PreviewAsync(SchoolScheduleInput input)
	{
		var scope = await RequireManageAsync(input.AcademicYearId);
		var entry = await schedules.FindAsync(input.Id);
		var previous = entry is not null && entry.TenantId == CurrentTenant.Id &&
			entry.AcademicYearId == input.AcademicYearId && IsOrganizer(entry, UserId) ? SchoolScheduleState.Read(entry) : null;
		SchoolScheduleRecurrence.ValidateTimingShape(input, previous?.Form);
		var (_, dates) = await ValidateForScheduleAsync(input, await academicYears.GetAsync(input.AcademicYearId));
		var invitees = await ResolveAsync(input, scope);
		ValidateChannelFormats(input, dates, invitees);
		return await PreviewAsync(input, invitees, previous, dates);
	}

	public async Task<List<SchoolScheduleRoom>> GetRoomsAsync(Guid academicYearId, DateTime localDate)
	{
		await RequireManageAsync(academicYearId);
		var year = await academicYears.GetAsync(academicYearId);
		if (localDate.Date < year.StartDate.Date || localDate.Date > year.EndDate.Date)
			throw SchoolScheduleRecurrence.Invalid("Choose a room date within the academic year.");
		return await roomBookings.ListAsync(localDate);
	}

	public async Task<List<SchoolScheduleSuggestion>> SuggestAsync(SchoolScheduleInput input)
	{
		var scope = await RequireManageAsync(input.AcademicYearId);
		if (input.AllDay || input.StartLocal is not { } start || input.EndLocal is not { } end || start.Date != end.Date || end <= start)
			throw SchoolScheduleRecurrence.Invalid("Choose a same-day timed slot to see suggested times.");
		var year = await academicYears.GetAsync(input.AcademicYearId);
		SchoolScheduleRecurrence.ValidateAcademicYearDates(input, year.StartDate, year.EndDate);
		SchoolScheduleRecurrence.ValidateFutureTimes(input, Now);
		var invitees = input.Kind == "Meeting" && (input.AudienceMode is not null || input.People.Count > 0) ? await ResolveAsync(input, scope) : [];
		var targets = invitees.Where(item => !item.Optional && item.UserId.HasValue).Select(item => item.UserId!.Value).Append(UserId).Distinct().ToArray();
		var unknown = invitees.Count(item => !item.Optional && item.UserId is null);
		var nearby = await AsyncExecuter.ToListAsync((await schedules.GetQueryableAsync()).Where(entry => entry.TenantId == CurrentTenant.Id &&
			entry.Scheduled && entry.Id != input.Id && (Enumerable.Contains(targets, entry.OrganizerId) || entry.InviteeUserIds.Any(id => Enumerable.Contains(targets, id)))));
		var busy = nearby.SelectMany(entry =>
		{
			var state = SchoolScheduleState.Read(entry);
			return state.Dates(start.AddDays(1), start.AddDays(-1)).Where(date => FormFor(state, date.Key).ShowAs != "Free")
				.Select(date => (Date: date, People: state.AudienceFor(date.Key).Select(item => item.UserId ?? Guid.Empty).Append(entry.OrganizerId).ToArray()));
		}).ToList();
		var zone = SchoolScheduleRecurrence.GetZone(input.TimeZone);
		var length = end - start;
		var suggestions = new List<SchoolScheduleSuggestion>();
		var ownEntry = await schedules.FindAsync(input.Id);
		var own = ownEntry is not null && ownEntry.TenantId == CurrentTenant.Id && ownEntry.OrganizerId == UserId ? SchoolScheduleState.Read(ownEntry) : null;
		var candidate = CopyForm(input);
		candidate.Repeat = null;
		for (var offset = 0; offset <= 6; offset++)
		{
			var nextStart = start.AddMinutes(30 * offset);
			var nextEnd = nextStart.Add(length);
			if (nextEnd.Date != start.Date) break;
			candidate.StartLocal = nextStart;
			candidate.EndLocal = nextEnd;
			var slot = SchoolScheduleRecurrence.Expand(candidate, zone, nextStart).Single();
			if (slot.Start <= Now || (await roomBookings.CheckAsync(candidate, [slot], own)).Count > 0) continue;
			var overlapping = busy.Where(item => item.Date.Start < slot.End && item.Date.End > slot.Start).SelectMany(item => item.People).ToHashSet();
			suggestions.Add(new SchoolScheduleSuggestion(nextStart, nextEnd, targets.Count(overlapping.Contains), unknown));
		}
		return suggestions.OrderBy(item => item.Conflicts).ThenBy(item => item.StartLocal).Take(5).ToList();
	}

	[UnitOfWork(true)]
	public async Task<SchoolScheduleDetail> SaveAsync(SchoolScheduleSave input)
	{
		var form = input.Form;
		var scope = await RequireManageAsync(form.AcademicYearId);
		if (form.Id == Guid.Empty || form.Kind is not ("Meeting" or "Event") || string.IsNullOrWhiteSpace(form.Title))
			throw SchoolScheduleRecurrence.Invalid("Choose a type and enter a title.");
		form.Title = form.Title.Trim();
		if (form.InboxFormat is not null && form.InboxFormat.Channel != CommunicationChannelType.InApp)
			throw SchoolScheduleRecurrence.Invalid("Choose the In-App format for schedule notifications.");
		if (form.EmailFormat is not null && form.EmailFormat.Channel != CommunicationChannelType.Email)
			throw SchoolScheduleRecurrence.Invalid("Choose the Email format for schedule notifications.");
		if (!form.Channels.Contains(CommunicationChannelType.InApp)) form.InboxFormat = null;
		if (!form.Channels.Contains(CommunicationChannelType.Email)) form.EmailFormat = null;
		form.Attachments = files.Validate(form.Id, CurrentTenant.Id, form.Attachments);
		var entry = await schedules.FindAsync(form.Id);
		if (entry is not null && (entry.TenantId != CurrentTenant.Id || !IsOrganizer(entry, UserId) || entry.AcademicYearId != form.AcademicYearId))
			throw new AbpAuthorizationException();
		var state = entry is null ? new SchoolScheduleState() : SchoolScheduleState.Read(entry);
		if (form.CoOrganizerIds.Count > 20 || form.CoOrganizerIds.Except(await StaffIdsIfNeededAsync(form, scope, form.CoOrganizerIds.Count > 0)).Any())
			throw SchoolScheduleRecurrence.Invalid("Choose co-organizers from assigned staff in the academic year.");
		if (entry is not null && entry.OrganizerId != UserId && !form.CoOrganizerIds.ToHashSet().SetEquals(state.Form.CoOrganizerIds))
			throw SchoolScheduleRecurrence.Invalid("Only the organizer can change co-organizers.");
		if (entry is not null)
		{
			if (form.Version is null && entry.Scheduled && input.Schedule && state.Form.Kind == form.Kind &&
				AudienceVersion(state.Invitees) == input.AudienceVersion) return ToDetail(entry, state, true);
			RequireVersion(entry, form.Version);
		}
		if (state.Cancelled || (entry?.Scheduled == true && (!input.Schedule || state.Form.Kind != form.Kind)))
			throw SchoolScheduleRecurrence.Invalid("This scheduled entry cannot be changed to a draft or another type.");
		if (input.Scope is not ("Occurrence" or "Following" or "Series")) throw SchoolScheduleRecurrence.Invalid("Choose a valid edit scope.");
		SchoolScheduleRecurrence.ValidateTimingShape(form, entry is null ? null : state.Form);
		var invitees = new List<SchoolScheduleInvitee>();
		var bookingDates = new List<SchoolScheduleSlot>();
		var year = await academicYears.GetAsync(form.AcademicYearId);
		if (form.AudienceMode == "CustomGroup")
			await LazyServiceProvider.LazyGetRequiredService<GroupAudienceReferences>()
				.RequireAvailableAsync(CurrentTenant.Id, form.AcademicYearId, form.GroupIds);
		if (input.Schedule)
		{
			var tenantId = CurrentTenant.Id ?? throw new AbpAuthorizationException();
			await settingsLock.AcquireAsync(tenantId, "event-types");
			var (category, dates) = await ValidateForScheduleAsync(form, year);
			invitees = await ResolveAsync(form, scope);
			ValidateChannelFormats(form, dates, invitees);
			if (AudienceVersion(invitees) != input.AudienceVersion)
				throw SchoolScheduleRecurrence.Invalid("The audience changed. Review the updated audience before scheduling.");
			bookingDates = dates;
			if (!category.HasBeenUsed)
			{
				category.HasBeenUsed = true;
				await eventTypes.UpdateAsync(category);
			}
		}
		else
		{
			SchoolScheduleRecurrence.ValidateAcademicYearDates(form, year.StartDate, year.EndDate);
			SchoolScheduleRecurrence.ValidateFutureTimes(form, Now);
		}
		if (entry is null)
		{
			entry = new SchoolSchedule(form.Id, CurrentTenant.Id, form.AcademicYearId, UserId, Now);
			state.Form = form;
			state.Invitees = invitees;
			if (input.Schedule) await roomBookings.ReserveAsync(form, state, bookingDates);
			if (input.Schedule) await notices.QueueAsync(entry, state, form, invitees, bookingDates, "Invited", Now);
			state.Save(entry, input.Schedule);
			await schedules.InsertAsync(entry, autoSave: true);
		}
		else if (entry.Scheduled && input.Scope == "Occurrence")
		{
			var original = RequireFutureOccurrence(state, input.OccurrenceKey);
			if (form.Repeat is not null) throw SchoolScheduleRecurrence.Invalid("Choose the series to change recurrence.");
			var date = bookingDates.Single() with { Key = original.Key };
			var originalAudience = state.AudienceFor(original.Key);
			await roomBookings.ReleaseAsync(state, [original.Key]);
			await roomBookings.ReserveAsync(form, state, [date]);
			SchoolScheduleNotifications.Supersede(state, original.Key, following: false, Now);
			await notices.QueueAsync(entry, state, form, Removed(originalAudience, invitees), [original], "Cancelled", Now, original.Key);
			await notices.QueueAsync(entry, state, form, invitees, [date], "Updated", Now, original.Key);
			state.Exceptions[original.Key] = new SchoolScheduleException(false, date, form, invitees);
			state.Save(entry);
			await schedules.UpdateAsync(entry, autoSave: true);
			return ToDetail(entry, state, true, original.Key);
		}
		else if (entry.Scheduled && (input.Scope == "Following" || state.Dates(Now.UtcDateTime.AddDays(2)).Any(item => item.Start <= Now)))
		{
			var cutoff = input.Scope == "Following" ? RequireFutureOccurrence(state, input.OccurrenceKey) : NextDate(state);
			state.Cutoff = DateTime.ParseExact(cutoff.Key, "yyyy-MM-dd", CultureInfo.InvariantCulture);
			state.CancelledFrom = null;
			state.CancelledBefore = null;
			await roomBookings.ReleaseAsync(state, state.Reservations.Keys.Where(key => string.CompareOrdinal(key, cutoff.Key) >= 0));
			SchoolScheduleNotifications.Supersede(state, cutoff.Key, following: true, Now);
			await notices.QueueAsync(entry, state, state.Form, Removed(state.Invitees, invitees), [cutoff], "Cancelled", Now);
			state.Save(entry);
			await schedules.UpdateAsync(entry);
			var nextId = GuidGenerator.Create();
			form.Attachments = files.Validate(form.Id, CurrentTenant.Id, form.Attachments, nextId);
			form.Id = nextId;
			entry = new SchoolSchedule(form.Id, CurrentTenant.Id, form.AcademicYearId, entry.OrganizerId, Now);
			state = new SchoolScheduleState { Form = form, Invitees = invitees };
			await roomBookings.ReserveAsync(form, state, bookingDates);
			await notices.QueueAsync(entry, state, form, invitees, bookingDates, "Updated", Now);
			state.Save(entry);
			await schedules.InsertAsync(entry, autoSave: true);
		}
		else
		{
			var wasScheduled = entry.Scheduled;
			var removed = Removed(state.Invitees, invitees);
			SchoolScheduleNotifications.Supersede(state, null, following: false, Now);
			if (wasScheduled) await notices.QueueAsync(entry, state, state.Form, removed, bookingDates, "Cancelled", Now);
			state.Form = form;
			state.Invitees = invitees;
			await roomBookings.ReleaseAsync(state, state.Reservations.Keys);
			if (input.Schedule)
			{
				bookingDates = bookingDates.Where(date => state.Exceptions.GetValueOrDefault(date.Key)?.Cancelled != true)
					.Select(date => state.Exceptions.GetValueOrDefault(date.Key)?.Date ?? date).OrderBy(date => date.Start).ToList();
				foreach (var group in bookingDates.GroupBy(date => FormFor(state, date.Key)))
					await roomBookings.ReserveAsync(group.Key, state, group.ToList());
			}
			if (input.Schedule) await notices.QueueAsync(entry, state, form, invitees, bookingDates, wasScheduled ? "Updated" : "Invited", Now);
			state.Save(entry, input.Schedule);
			await schedules.UpdateAsync(entry, autoSave: true);
		}
		return ToDetail(entry, state, true);
	}

	public async Task CancelAsync(Guid id, SchoolScheduleCancel input)
	{
		var entry = await GetManagedAsync(id, input.Version);
		if (!entry.Scheduled)
		{
			var draft = SchoolScheduleState.Read(entry);
			draft.Cancelled = true;
			draft.Save(entry, scheduled: true);
			await schedules.UpdateAsync(entry, autoSave: true);
			return;
		}
		var state = SchoolScheduleState.Read(entry);
		if (input.Scope == "Occurrence")
		{
			var occurrence = RequireFutureOccurrence(state, input.OccurrenceKey);
			await roomBookings.ReleaseAsync(state, [occurrence.Key]);
			SchoolScheduleNotifications.Supersede(state, occurrence.Key, following: false, Now);
			await notices.QueueAsync(entry, state, FormFor(state, occurrence.Key), state.AudienceFor(occurrence.Key), [occurrence], "Cancelled", Now, occurrence.Key);
			state.Exceptions[occurrence.Key] = (state.Exceptions.GetValueOrDefault(occurrence.Key) ?? new SchoolScheduleException(false))
				with { Cancelled = true, Date = occurrence };
			var now = Now;
			if (!state.Dates(now.UtcDateTime.AddYears(10)).Any(date => date.End > now))
			{
				state.Cutoff = DateTime.ParseExact(occurrence.Key, "yyyy-MM-dd", CultureInfo.InvariantCulture);
				state.Cancelled = true;
			}
		}
		else if (input.Scope is "Following" or "Series")
		{
			var occurrence = input.Scope == "Following" ? RequireFutureOccurrence(state, input.OccurrenceKey) : NextDate(state);
			await roomBookings.ReleaseAsync(state, state.Reservations.Keys.Where(key => string.CompareOrdinal(key, occurrence.Key) >= 0));
			SchoolScheduleNotifications.Supersede(state, input.Scope == "Series" ? null : occurrence.Key, following: true, Now);
			await notices.QueueAsync(entry, state, state.Form, state.Invitees.Concat(state.Exceptions.Values.SelectMany(item => item.Invitees ?? [])).ToList(), [occurrence], "Cancelled", Now);
			if (state.CancelledFrom is null) state.CancelledBefore = state.Cutoff;
			state.CancelledFrom = DateTime.ParseExact(occurrence.Key, "yyyy-MM-dd", CultureInfo.InvariantCulture);
			state.Cutoff = state.CancelledFrom;
			var now = Now;
			state.Cancelled = input.Scope == "Series" || !state.Dates(state.Cutoff.Value).Any(date => date.End > now);
		}
		else throw SchoolScheduleRecurrence.Invalid("Choose a valid cancellation scope.");
		state.Save(entry);
		await schedules.UpdateAsync(entry, autoSave: true);
	}

	public async Task RespondAsync(Guid id, SchoolScheduleResponse input)
	{
		var entry = await GetEntryAsync(id);
		var state = SchoolScheduleState.Read(entry);
		var occurrence = RequireFutureOccurrence(state, input.OccurrenceKey);
		var portalLinks = await accounts.GetCurrentLinksAsync(UserId);
		if (!entry.Scheduled || !state.AudienceFor(occurrence.Key).Any(item => SchoolScheduleAccounts.Includes(item, UserId, portalLinks))) throw new AbpAuthorizationException();
		var form = FormFor(state, occurrence.Key);
		if (form.ResponseMode == "Rsvp" && input.Response is "Accepted" or "Tentative" or "Declined" && input.Guests == 0)
		{
			var portalInvitees = state.AudienceFor(occurrence.Key).Where(item => item.UserId == UserId)
				.SelectMany(SchoolScheduleAccounts.Associations).Distinct().ToList();
			if (portalInvitees.Any(link => link.AccountType == "guardian"))
			{
				var children = portalInvitees.Where(link => link.AccountType == "guardian" &&
					portalLinks.Contains((link.StudentId, link.AccountType))).Select(link => link.StudentId).Distinct().ToList();
				if (children.Count == 0) throw new AbpAuthorizationException();
				var child = input.StudentId ?? (children.Count == 1 ? children[0] : Guid.Empty);
				if (!children.Contains(child)) throw SchoolScheduleRecurrence.Invalid("Choose an invited child.");
				if (input.EntireSeries && (state.Form.ResponseMode != "Rsvp" || !state.Invitees.Any(item =>
					SchoolScheduleAccounts.IncludesChild(item, UserId, child, portalLinks, "guardian"))))
					throw SchoolScheduleRecurrence.Invalid("Respond to this occurrence only.");
				if (state.SetChildAnswer(input.EntireSeries ? "series" : occurrence.Key, UserId, child, input.Response))
				{
					state.Save(entry);
					await schedules.UpdateAsync(entry, autoSave: true);
				}
				return;
			}
			if (input.StudentId.HasValue) throw new AbpAuthorizationException();
			if (input.EntireSeries && (state.Form.ResponseMode != "Rsvp" || !state.Invitees.Any(item => item.UserId == UserId)))
				throw SchoolScheduleRecurrence.Invalid("Respond to this occurrence only.");
			SetAnswer(state, input.EntireSeries ? "series" : occurrence.Key, input);
		}
		else if (form.ResponseMode == "Registration" && input.Response is "Registered" or "Withdrawn" && !input.EntireSeries)
		{
			if (input.Response == "Registered")
			{
				if (input.Guests < 0 || input.Guests > (form.CollectGuests ? form.MaximumGuests ?? 0 : 0))
					throw SchoolScheduleRecurrence.Invalid("The guest count is outside the allowed range.");
				if (form.RegistrationClosesMinutesBefore is { } minutes && Now >= occurrence.Start.AddMinutes(-minutes))
					throw SchoolScheduleRecurrence.Invalid("Registration has closed.");
				var occupied = state.Responses.GetValueOrDefault(occurrence.Key)?.Where(item => item.Key != UserId && item.Value.Response == "Registered")
					.Sum(item => item.Value.Guests + 1) ?? 0;
				if (form.Capacity is { } capacity && occupied + 1 + input.Guests > capacity)
					throw SchoolScheduleRecurrence.Invalid("This occurrence has reached its capacity.");
			}
			SetAnswer(state, occurrence.Key, input);
		}
		else throw SchoolScheduleRecurrence.Invalid("This response is unavailable for the selected occurrence.");
		state.Save(entry);
		await schedules.UpdateAsync(entry, autoSave: true);
	}

	public async Task SetResourcesAsync(Guid id, SchoolScheduleResources input)
	{
		var entry = await GetManagedAsync(id, input.Version);
		var state = SchoolScheduleState.Read(entry);
		if (!entry.Scheduled || state.Occurrence(input.OccurrenceKey) is not { } occurrence || occurrence.End > Now || input.Text?.Length > 10000)
			throw SchoolScheduleRecurrence.Invalid("Resources can be added to a completed occurrence.");
		if (string.IsNullOrWhiteSpace(input.Text)) state.Resources.Remove(occurrence.Key);
		else state.Resources[occurrence.Key] = input.Text.Trim();
		if (input.Files is { } attachments) state.ResourceFiles[occurrence.Key] = files.Validate(id, CurrentTenant.Id, attachments);
		state.Save(entry);
		await schedules.UpdateAsync(entry, autoSave: true);
	}

	public async Task<SchoolScheduleAttachment> UploadAsync(Guid id, Guid academicYearId, IRemoteStreamContent file)
	{
		await RequireManageAsync(academicYearId);
		if (id == Guid.Empty) throw SchoolScheduleRecurrence.Invalid("Open a schedule before uploading attachments.");
		var entry = await schedules.FindAsync(id);
		if (entry is not null && (entry.TenantId != CurrentTenant.Id || entry.AcademicYearId != academicYearId || !IsOrganizer(entry, UserId)))
			throw new AbpAuthorizationException();
		return await files.UploadAsync(id, CurrentTenant.Id, file.FileName ?? "", file.ContentLength ?? 0, file.GetStream());
	}

	public async Task<(SchoolScheduleAttachment Attachment, Stream Content)> DownloadAsync(Guid id, Guid attachmentId, string? occurrenceKey)
	{
		var entry = await GetEntryAsync(id);
		var state = SchoolScheduleState.Read(entry);
		var managed = IsOrganizer(entry, UserId) && await CanManageAsync(entry.AcademicYearId);
		var details = ToDetail(entry, state, managed, occurrenceKey, managed ? [] : await accounts.GetCurrentLinksAsync(UserId));
		if (!managed && (state.Cancelled || details.State == "Cancelled")) throw new EntityNotFoundException(typeof(SchoolSchedule), id);
		var key = details.Occurrence?.Key;
		var item = FormFor(state, key).Attachments.Concat(key is null ? [] : state.ResourceFiles.GetValueOrDefault(key) ?? [])
			.FirstOrDefault(attachment => attachment.Id == attachmentId) ?? throw new EntityNotFoundException(typeof(SchoolSchedule), id);
		return await files.OpenAsync(id, CurrentTenant.Id, item);
	}

	private void SetAnswer(SchoolScheduleState state, string key, SchoolScheduleResponse input)
	{
		if (!state.Responses.TryGetValue(key, out var answers)) state.Responses[key] = answers = new();
		answers[UserId] = new SchoolScheduleAnswer(input.Response, input.Response == "Registered" ? input.Guests : 0);
	}

	private async Task<bool> HasManagePermissionAsync() =>
		await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Communication.Announcements.Add) ||
		await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Communication.Campaigns.Add);

	private async Task<UserScopeContext> RequireManageAsync(Guid academicYearId)
	{
		if (!await CanManageAsync(academicYearId)) throw new AbpAuthorizationException();
		return await scopes.GetUserScopeAsync(UserId);
	}

	private async Task<SchoolSchedule> GetEntryAsync(Guid id)
	{
		var entry = await schedules.FindAsync(id);
		if (entry is null || entry.TenantId != CurrentTenant.Id) throw new EntityNotFoundException(typeof(SchoolSchedule), id);
		if (!(IsOrganizer(entry, UserId) && await CanManageAsync(entry.AcademicYearId)) && !(entry.Scheduled && entry.InviteeUserIds.Contains(UserId)))
			throw new EntityNotFoundException(typeof(SchoolSchedule), id);
		return entry;
	}

	private async Task<SchoolSchedule> GetManagedAsync(Guid id, string version)
	{
		var entry = await GetEntryAsync(id);
		if (!IsOrganizer(entry, UserId)) throw new AbpAuthorizationException();
		await RequireManageAsync(entry.AcademicYearId);
		RequireVersion(entry, version);
		return entry;
	}

	private static void RequireVersion(SchoolSchedule entry, string? version)
	{
		if (entry.Version != version) throw SchoolScheduleRecurrence.Invalid("This entry changed. Reopen it and review the latest version.");
	}

	private static void ValidateChannelFormats(SchoolScheduleInput form, List<SchoolScheduleSlot> dates,
		List<SchoolScheduleInvitee> invitees)
	{
		if (form.Private) return;
		var longestName = invitees.Select(person => person.Name).OrderByDescending(name => name?.Length ?? 0).FirstOrDefault();
		foreach (var format in new[] { form.InboxFormat, form.EmailFormat })
		{
			if (format is null || !form.Channels.Contains(format.Channel)) continue;
			var expected = format == form.InboxFormat ? CommunicationChannelType.InApp : CommunicationChannelType.Email;
			if (format.Channel != expected)
				throw SchoolScheduleRecurrence.Invalid("Choose the correct channel format for schedule notifications.");
			var result = SchoolScheduleInboxDelivery.Preview(form, dates.FirstOrDefault(), longestName,
				requireContent: true, channel: expected);
			if (result.Errors.Count > 0)
				throw SchoolScheduleRecurrence.Invalid($"{expected}: " + string.Join(" ", result.Errors).Replace("an announcement message", "a schedule message"));
		}
	}

	private static string? AudienceDescription(SchoolScheduleListItem row) => row.GroupNames.Count > 0
		? string.Join(", ", row.GroupNames)
		: row.Invitees is int count ? $"{count} invitee{(count == 1 ? "" : "s")}" : null;

	private static bool MatchesFilter(SchoolScheduleListItem row, CommunicationColumnFilter filter) => filter.Column switch
	{
		"title" => filter.Text(row.Title),
		"kind" => filter.Text(row.Kind),
		"audience" => row.GroupNames.Any(filter.Text) || filter.Text(AudienceDescription(row)),
		"start" => filter.Date(row.Date?.Start, SchoolScheduleRecurrence.GetZone(row.TimeZone)),
		"end" => filter.Date(row.AllDay ? row.Date?.End.AddDays(-1) : row.Date?.End, SchoolScheduleRecurrence.GetZone(row.TimeZone)),
		"location" => filter.Text(row.Location),
		"state" => filter.Text(row.State),
		_ => false
	};

	private static bool IsOrganizer(SchoolSchedule entry, Guid userId) => entry.OrganizerId == userId || entry.CoOrganizerIds.Contains(userId);

	private async Task<Guid[]> StaffIdsAsync(Guid year, UserScopeContext scope)
	{
		if (!scope.HasAcademicYearWideScope(year)) return [];
		var lookup = LazyServiceProvider.LazyGetRequiredService<EmployeeOrganizationScopeLookupReader>();
		var resolver = LazyServiceProvider.LazyGetRequiredService<EmployeeOrganizationScopeResolver>();
		var stages = await lookup.LoadStageInfosAsync(year);
		var assigned = (await resolver.GetUserIdsWithAnyStageAsync(stages.Select(item => item.Id), year)).ToArray();
		if (assigned.Length == 0) return [];
		var employees = LazyServiceProvider.LazyGetRequiredService<IEmployeeRepository>();
		return (await AsyncExecuter.ToListAsync((await employees.GetQueryableAsync()).Where(item => item.UserId.HasValue &&
			Enumerable.Contains(assigned, item.UserId.Value)).Select(item => item.UserId!.Value).Distinct())).ToArray();
	}

	private Task<Guid[]> StaffIdsIfNeededAsync(SchoolScheduleInput form, UserScopeContext scope, bool needed) =>
		needed ? StaffIdsAsync(form.AcademicYearId, scope) : Task.FromResult(Array.Empty<Guid>());

	private async Task<(EventType Category, List<SchoolScheduleSlot> Dates)> ValidateForScheduleAsync(SchoolScheduleInput form, AcademicYear year)
	{
		if (form.Kind is not ("Meeting" or "Event") || string.IsNullOrWhiteSpace(form.Title) || !Guid.TryParse(form.Category, out var category))
			throw SchoolScheduleRecurrence.Invalid("Enter a title and select a valid category.");
		var type = await eventTypes.FindAsync(category);
		if (type is null || type.TenantId != CurrentTenant.Id || !type.IsActive || type.IsMeeting != (form.Kind == "Meeting"))
			throw SchoolScheduleRecurrence.Invalid("Choose an active category for this type.");
		var dates = SchoolScheduleRecurrence.MakeAcademicYearDates(form, year.StartDate, year.EndDate);
		if (dates.Count == 0 || dates[0].Start <= Now) throw SchoolScheduleRecurrence.Invalid("Choose a start time in the future.");
		if (form.LocationMode is not ("InPerson" or "Online" or "Hybrid") ||
			(form.LocationMode is "InPerson" or "Hybrid" && form.RoomId is null && string.IsNullOrWhiteSpace(form.Venue)) ||
			(form.LocationMode is "Online" or "Hybrid" && (!Uri.TryCreate(form.JoinLink, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps)))
			throw SchoolScheduleRecurrence.Invalid("Choose the location and enter a venue or HTTPS join link as required.");
		if (form.ResponseMode is not ("CalendarOnly" or "Rsvp" or "Registration") || form.Kind == "Meeting" && form.ResponseMode == "Registration" ||
			form.ResponseMode == "Registration" && (form.Capacity is <= 0 || form.RegistrationClosesMinutesBefore is <= 0 or > 525600 ||
				form.CollectGuests && form.MaximumGuests is null or < 1 or > 100))
			throw SchoolScheduleRecurrence.Invalid("Check the response mode, registration deadline, capacity and guest limit.");
		if (form.ShowAs is not ("Free" or "Busy" or "Tentative" or "OutOfOffice")) throw SchoolScheduleRecurrence.Invalid("Choose a calendar availability status.");
		if (form.Reminders.Any(item => item is < 1 or > 525600) || form.Reminders.Distinct().Count() != form.Reminders.Count)
			throw SchoolScheduleRecurrence.Invalid("Use unique reminder times before each occurrence.");
		if (form.Reminders.Count > 5 || form.Channels.Any(channel => !SchoolScheduleNotificationSource.Definition.SupportedChannels.Contains(channel)))
			throw SchoolScheduleRecurrence.Invalid("Choose supported delivery channels and up to five reminders.");
		if (form.Channels.Count > 0)
		{
			var configured = await LazyServiceProvider.LazyGetRequiredService<ConfiguredCommunicationChannels>().ReadAsync();
			if (form.Channels.Except(configured).Any())
				throw SchoolScheduleRecurrence.Invalid("Choose delivery channels enabled in Notification Channels.");
		}
		if (form.LocationMode == "InPerson") form.JoinLink = null;
		if (form.LocationMode == "Online") { form.Venue = null; form.RoomId = null; }
		if (form.Kind == "Meeting") form.Programme = null;
		else form.Agenda = null;
		return (type, dates);
	}

	private async Task<List<SchoolScheduleInvitee>> ResolveAsync(SchoolScheduleInput form, UserScopeContext scope)
	{
		var invitees = new List<SchoolScheduleInvitee>();
		var emailSelected = form.Channels.Contains(CommunicationChannelType.Email);
		var requestedFields = form.Private ? [] : AnnouncementFormatRenderer.ReferencedRecipientFields(
			new[] { form.InboxFormat, form.EmailFormat }.OfType<AnnouncementChannelFormatDto>()
				.Where(format => form.Channels.Contains(format.Channel)));
		if (form.AudienceMode is not (null or "AutoGroup" or "CustomGroup") || form.People.Count > 100 || form.GroupIds.Count > 50 ||
			form.People.Any(item => item.Kind is not ("Student" or "Parents" or "Staff") || item.Id == Guid.Empty))
			throw SchoolScheduleRecurrence.Invalid("Choose a valid group or named invitees.");
		async Task AddAsync(CommunicationAudienceDefinitionDto definition, bool optional, string? directKind = null)
		{
			var result = await audience.ResolveAsync(Guid.Empty, definition, form.AcademicYearId, scope, emailSelected,
				includeAnnouncementFields: requestedFields.Count > 0);
			if (result.BlockingIssues.Count > 0 || result.HasInvalidAcademicScope || directKind is not null && result.Issues.Count > 0)
				throw SchoolScheduleRecurrence.Invalid((result.BlockingIssues.FirstOrDefault() ?? result.Issues.FirstOrDefault()) ?? "The audience is outside the permitted scope.");
			var matching = result.Recipients.Where(item => (item.IsEligible || emailSelected) && (directKind switch
			{
				"Student" => item.RecipientType == "Student",
				"Parents" => item.RecipientType == "ParentGuardian",
				"Staff" => item.UserId.HasValue,
				_ => true
			})).ToList();
			if (directKind is not null && matching.Count == 0) throw SchoolScheduleRecurrence.Invalid("No eligible recipient matched the selected person.");
			invitees.AddRange(await accounts.ResolveAsync(matching, form.Kind == "Meeting" && optional, emailSelected,
				result.AnnouncementFields, requestedFields));
		}
		if (form.AudienceMode == "AutoGroup")
			await AddAsync(new CommunicationAudienceDefinitionDto { AutoGroup = form.AutoGroup ?? new() }, form.OptionalGroup);
		if (form.AudienceMode == "CustomGroup")
		{
			if (form.GroupIds.Count == 0) throw SchoolScheduleRecurrence.Invalid("Choose a saved group or clear the group audience.");
			await AddAsync(new CommunicationAudienceDefinitionDto { GroupIds = form.GroupIds }, form.OptionalGroup);
		}
		var staff = form.People.Where(person => person.Kind == "Staff").ToList();
		if (staff.Select(person => person.Id).Except(await StaffIdsIfNeededAsync(form, scope, staff.Count > 0)).Any())
			throw SchoolScheduleRecurrence.Invalid("Choose staff assigned to the current academic year.");
		foreach (var group in form.People.GroupBy(person => (person.Kind, person.Optional)))
			await AddAsync(new CommunicationAudienceDefinitionDto
			{
				StudentIds = group.Key.Kind == "Staff" ? [] : group.Select(item => item.Id).Distinct().ToList(),
				UserIds = group.Key.Kind == "Staff" ? group.Select(item => item.Id).Distinct().ToList() : [], ParentsFirst = group.Key.Kind == "Parents",
				IncludeStudentsWhenEligible = group.Key.Kind == "Student"
			}, group.Key.Optional, directKind: group.Key.Kind);
		if (invitees.Count == 0) throw SchoolScheduleRecurrence.Invalid("Choose at least one eligible invitee.");
		return invitees.GroupBy(item => (item.UserId.HasValue, Key: item.UserId ?? item.Id))
			.Select(group => group.OrderBy(item => item.Email == null).ThenBy(item => item.Optional).First() with
			{
				Optional = group.All(item => item.Optional),
				PortalAssociations = group.SelectMany(SchoolScheduleAccounts.Associations).Distinct()
					.OrderBy(link => link.StudentId).ThenBy(link => link.AccountType).ToList()
			})
			.OrderBy(item => item.UserId ?? item.Id).ToList();
	}

	private async Task<SchoolSchedulePreview> PreviewAsync(SchoolScheduleInput form, List<SchoolScheduleInvitee> invitees,
		SchoolScheduleState? previous, List<SchoolScheduleSlot> dates)
	{
		var warnings = new List<string>();
		CommunicationEmailReach? email = null;
		if (form.Channels.Contains(CommunicationChannelType.Email))
		{
			var delivery = LazyServiceProvider.LazyGetRequiredService<SchoolScheduleEmailDelivery>();
			var provider = await delivery.GetProviderAsync();
			if (provider is null) warnings.Add("Email delivery is unavailable. Check the school’s email provider settings.");
			email = new(provider is null ? 0 : (await delivery.DestinationsAsync(invitees, provider)).Length,
				invitees.Count(item => item.Email is null));
		}
		if (form.Channels.Any(channel => channel is CommunicationChannelType.Sms or CommunicationChannelType.WhatsApp))
		{
			var resolver = LazyServiceProvider.LazyGetRequiredService<NotificationEffectiveRuleResolver>();
			var rule = await resolver.ResolveAsync(SchoolScheduleNotificationSource.Event, NotificationRuleScope.Create(form.AcademicYearId));
			if (rule is not { IsEnabled: true })
				warnings.Add("SMS and WhatsApp require an enabled notification rule for this schedule.");
		}
		if (invitees.Any(item => !item.UserId.HasValue)) warnings.Add("Some invitees have no linked account for their in-app calendar.");
		if (form.Reminders.Any(minutes => dates[0].Start.AddMinutes(-minutes) <= Now)) warnings.Add("A reminder for the first occurrence is already past.");
		var conflicts = await roomBookings.CheckAsync(form, dates, previous);
		return new SchoolSchedulePreview(invitees.Count, invitees.Count(item => !item.Optional), invitees.Count(item => item.Optional),
			AudienceVersion(invitees), dates.Take(40).ToList(), dates.Count, warnings, conflicts, email);
	}

	private static string AudienceVersion(List<SchoolScheduleInvitee> invitees)
	{
		var values = invitees.Select(item => $"{item.UserId ?? item.Id:N}:{item.Optional}" +
			(item.Email is null ? string.Empty : $":{item.Email}") +
			string.Concat(SchoolScheduleAccounts.Associations(item).OrderBy(link => link.StudentId).ThenBy(link => link.AccountType)
				.Select(link => $":{link.StudentId:N}:{link.AccountType}")));
		return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('|', values))));
	}

	private static List<SchoolScheduleInvitee> Removed(List<SchoolScheduleInvitee> before, List<SchoolScheduleInvitee> after)
	{
		var remaining = after.Select(item => item.UserId ?? item.Id).ToHashSet();
		var remainingEmails = after.Select(item => item.Email).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
		return before.Where(item => !remaining.Contains(item.UserId ?? item.Id))
			.Select(item => item.Email is { } email && remainingEmails.Contains(email)
				? item with { Email = null, EmailRecipientId = null } : item)
			.Where(item => item.UserId.HasValue || item.Email != null).ToList();
	}

	private SchoolScheduleSlot RequireFutureOccurrence(SchoolScheduleState state, string? key) =>
		key is not null && state.Occurrence(key) is { } date && date.Start > Now ? date : throw SchoolScheduleRecurrence.Invalid("Choose an upcoming occurrence.");

	private SchoolScheduleSlot NextDate(SchoolScheduleState state) => state.Dates(Now.UtcDateTime.AddYears(10), Now.UtcDateTime.AddDays(-2))
		.FirstOrDefault(date => date.Start > Now) ?? throw SchoolScheduleRecurrence.Invalid("This series has no upcoming occurrences.");

	private static IEnumerable<SchoolScheduleSlot> VisibleDates(SchoolScheduleState state, Guid user, bool managed, DateTimeOffset now,
		HashSet<(Guid Student, string Type)> portalLinks)
	{
		if (state.Form.StartLocal is not { } start) return [];
		var dates = state.Dates(now.UtcDateTime.AddYears(2), now.UtcDateTime.AddYears(-2));
		if (state.Form.Repeat is null) dates = state.Dates(start.Date);
		return dates.Where(date => managed || state.AudienceFor(date.Key).Any(item => SchoolScheduleAccounts.Includes(item, user, portalLinks))).OrderBy(date => date.Start);
	}

	private SchoolScheduleDetail ToDetail(SchoolSchedule entry, SchoolScheduleState state, bool managed, string? key = null,
		HashSet<(Guid Student, string Type)>? portalLinks = null)
	{
		var now = Now;
		portalLinks ??= [];
		var dates = entry.Scheduled ? VisibleDates(state, UserId, managed, now, portalLinks).ToList() : [];
		var selected = key is not null && HasCalendarDates(entry, state.Form) ? state.CalendarOccurrence(key) : null;
		var cancelled = key is null ? state.Cancelled || (dates.Count == 0 && state.AllOccurrencesCancelled()) : selected?.Cancelled == true;
		var date = key is null ? dates.FirstOrDefault(item => item.End > now) ?? dates.LastOrDefault() : selected?.Slot;
		var audience = state.AudienceFor(date?.Key);
		var hasInvitation = audience.Any(person => SchoolScheduleAccounts.Includes(person, UserId, portalLinks));
		if (key is not null && date is null || !managed && (!hasInvitation || !cancelled && date is null))
			throw new EntityNotFoundException(typeof(SchoolSchedule), entry.Id);
		var form = CopyForm(FormFor(state, date?.Key));
		form.Id = entry.Id;
		form.Version = managed ? entry.Version : null;
		if (date is not null && key is not null)
		{
			var zone = SchoolScheduleRecurrence.GetZone(form.TimeZone);
			form.StartLocal = TimeZoneInfo.ConvertTime(date.Start, zone).DateTime;
			form.EndLocal = TimeZoneInfo.ConvertTime(date.End, zone).DateTime.AddDays(form.AllDay ? -1 : 0);
		}
		if (!managed)
		{
			form.AutoGroup = null; form.GroupIds = []; form.People = []; form.CoOrganizerIds = [];
			form.InboxFormat = null;
			form.EmailFormat = null;
			form.Attachments = form.Attachments.Select(item => item with { Token = null }).ToList();
			if (cancelled || state.Cancelled) { form.JoinLink = null; form.Description = null; form.Agenda = null; form.Programme = null; form.Attachments = []; }
		}
		var myInvitation = audience.FirstOrDefault(item => item.UserId == UserId);
		var myGuardianChildren = myInvitation is not null && form.ResponseMode == "Rsvp"
			? SchoolScheduleAccounts.Associations(myInvitation).Where(link => link.AccountType == "guardian" && portalLinks.Contains((link.StudentId, link.AccountType))).ToList() : [];
		var answer = myGuardianChildren.Count == 1 ? state.ChildAnswerFor(date?.Key, myInvitation!, myGuardianChildren[0].StudentId) :
			myGuardianChildren.Count > 1 ? null : state.AnswerFor(date?.Key, UserId);
		var answers = managed ? audience.Where(item => item.UserId.HasValue).SelectMany(item => ResponsesFor(state, date?.Key, form.ResponseMode, item)).ToList() : [];
		return new SchoolScheduleDetail(form, GetStatus(entry, cancelled, date, now), managed, dates.Where(item => item.End > now).Take(40).ToList(),
			managed ? audience.Count : 0, date, answer?.Response, answers.Count(item => item?.Response == "Accepted"),
			answers.Count(item => item?.Response == "Tentative"), answers.Count(item => item?.Response == "Declined"),
			answers.Where(item => item?.Response == "Registered").Sum(item => 1 + item!.Guests),
			!cancelled && date is not null && date.Start > now && hasInvitation && form.ResponseMode != "CalendarOnly" &&
			(form.ResponseMode != "Rsvp" || myInvitation is null || !SchoolScheduleAccounts.Associations(myInvitation).Any(link => link.AccountType == "guardian") || myGuardianChildren.Count == 1),
			date is not null ? state.Resources.GetValueOrDefault(date.Key) : null,
			managed ? WithVersion(CopyForm(state.Form), entry) : null,
			date is not null && state.ResourceFiles.TryGetValue(date.Key, out var attachments)
				? attachments.Select(item => managed ? item : item with { Token = null }).ToList() : [],
			managed ? RemainingCount(state, date?.Key) : null,
			managed ? RemainingCount(state, dates.FirstOrDefault(item => item.Start > now)?.Key) : null)
		{
			ResponseOpportunityCount = managed && form.ResponseMode == "Rsvp" ? answers.Count : null
		};
	}

	private static IEnumerable<SchoolScheduleAnswer?> ResponsesFor(SchoolScheduleState state, string? key, string mode, SchoolScheduleInvitee person)
	{
		if (mode == "Rsvp")
		{
			var children = SchoolScheduleAccounts.Associations(person).Where(link => link.AccountType == "guardian").Select(link => link.StudentId).Distinct().ToList();
			if (children.Count > 0) return children.Select(child => state.ChildAnswerFor(key, person, child));
		}
		return [state.AnswerFor(key, person.UserId!.Value)];
	}

	private static int? RemainingCount(SchoolScheduleState state, string? key)
	{
		if (key is null || state.Form.StartLocal is not { } start || state.Form.Repeat is not { EndMode: "After" }) return null;
		return SchoolScheduleRecurrence.Expand(state.Form, SchoolScheduleRecurrence.GetZone(state.Form.TimeZone), state.Cutoff?.AddDays(-1) ?? start.AddYears(10))
			.Count(date => string.CompareOrdinal(date.Key, key) >= 0);
	}

	private static SchoolScheduleInput CopyForm(SchoolScheduleInput form) => JsonSerializer.Deserialize<SchoolScheduleInput>(JsonSerializer.Serialize(form))!;

	private static SchoolScheduleInput WithVersion(SchoolScheduleInput form, SchoolSchedule entry)
	{
		form.Id = entry.Id;
		form.Version = entry.Version;
		return form;
	}

	private static SchoolScheduleInput FormFor(SchoolScheduleState state, string? key) =>
		key is not null && state.Exceptions.TryGetValue(key, out var exception) && exception.Form is not null ? exception.Form : state.Form;

	private static string GetStatus(SchoolSchedule entry, bool cancelled, SchoolScheduleSlot? date, DateTimeOffset now,
		IReadOnlyCollection<CommunicationCampaign>? delivery = null)
	{
		if (!entry.Scheduled) return "Draft";
		if (cancelled) return "Cancelled";
		if (date is null || date.End <= now) return "Completed";
		if (date.Start <= now) return "Ongoing";
		if (delivery is { Count: > 0 })
		{
			if (delivery.Any(item => item.Status == CommunicationCampaignStatus.Queued || item.Status == CommunicationCampaignStatus.Sending)) return "Sending";
			if (delivery.All(item => item.Status == CommunicationCampaignStatus.Failed)) return "Failed";
		}
		return "Scheduled";
	}
}
