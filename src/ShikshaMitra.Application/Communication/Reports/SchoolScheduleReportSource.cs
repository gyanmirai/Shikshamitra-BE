using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp.Authorization;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Timing;
using Volo.Abp.Users;

namespace ShikshaMitra.Communication;

public class SchoolScheduleReportSource(
	IRepository<SchoolSchedule, Guid> schedules, IRepository<IdentityUser, Guid> users,
	ICurrentTenant tenant, ICurrentUser currentUser, IClock clock, IAsyncQueryableExecuter queries)
	: ITransientDependency
{
	internal async Task<List<ScheduleReportRow>> ReadAsync(CommunicationReportFilters filters, string kind)
	{
		var entries = await queries.ToListAsync(await ManagedSchedulesAsync(filters.AcademicYearId));
		var now = new DateTimeOffset(clock.Now.ToUniversalTime());
		var from = filters.FromDate!.Value;
		var to = filters.ToDate!.Value;
		var result = new List<ScheduleReportRow>();
		foreach (var entry in entries)
		{
			var state = SchoolScheduleState.Read(entry);
			if (state.Form.StartLocal is null) continue;
			var through = to.AddDays(1).ToDateTime(TimeOnly.MinValue);
			var zone = SchoolScheduleRecurrence.GetZone(state.Form.TimeZone);
			// Expand through moved occurrence keys even when the original date is outside the selected range.
			var changedKeys = state.Exceptions.Keys.Select(key => DateTime.ParseExact(key, "yyyy-MM-dd", CultureInfo.InvariantCulture));
			through = changedKeys.Append(through).Max();
			foreach (var original in SchoolScheduleRecurrence.Expand(state.Form, zone, through))
			{
				state.Exceptions.TryGetValue(original.Key, out var exception);
				var slot = exception?.Date ?? original;
				var form = exception?.Form ?? state.Form;
				var date = DateOnly.FromDateTime(slot.Start.ToOffset(CommunicationReportRows.SchoolOffset).DateTime);
				if (form.Kind != kind || date < from || date > to) continue;
				if (filters.Search is { Length: > 0 } search &&
					!form.Title.Contains(search, StringComparison.OrdinalIgnoreCase) &&
					!entry.Id.ToString().Equals(search, StringComparison.OrdinalIgnoreCase)) continue;
				var originalDate = TimeZoneInfo.ConvertTime(original.Start, zone).Date;
				var cancelled = exception?.Cancelled == true || state.Cutoff <= originalDate ||
					(state.Cancelled && state.Cutoff is null);
				var status = cancelled ? "Cancelled" : slot.End <= now ? "Completed" : slot.Start <= now ? "Ongoing" : "Scheduled";
				if (filters.Status == null || filters.Status == status)
					result.Add(new(entry.Id, entry.OrganizerId, slot, form, status, state.AudienceFor(slot.Key).Count));
			}
		}
		return result.OrderBy(row => row.Slot.Start).ThenBy(row => row.Id).ThenBy(row => row.Slot.Key).ToList();
	}

	internal async Task EnsureManagedAsync(Guid yearId, Guid[] ids)
	{
		if (ids.Length == 0) return;
		var count = await queries.CountAsync((await ManagedSchedulesAsync(yearId))
			.Where(item => Enumerable.Contains(ids, item.Id)));
		if (count != ids.Length) throw new AbpAuthorizationException();
	}

	internal async Task<Dictionary<Guid, string>> OrganizerNamesAsync(Guid[] ids) =>
		(await queries.ToListAsync((await users.GetQueryableAsync())
			.Where(user => user.TenantId == tenant.Id && Enumerable.Contains(ids, user.Id))
			.Select(user => new { user.Id, user.UserName, user.Name, user.Surname })))
		.ToDictionary(user => user.Id, user => string.IsNullOrWhiteSpace(user.Name)
			? user.UserName : (user.Name + " " + user.Surname).Trim());

	private async Task<IQueryable<SchoolSchedule>> ManagedSchedulesAsync(Guid yearId)
	{
		var userId = currentUser.Id ?? throw new AbpAuthorizationException();
		return (await schedules.GetQueryableAsync()).Where(item => item.TenantId == tenant.Id
			&& item.AcademicYearId == yearId && item.Scheduled
			&& (item.OrganizerId == userId || item.CoOrganizerIds.Contains(userId)));
	}
}

internal sealed record ScheduleReportRow(Guid Id, Guid Organizer, SchoolScheduleSlot Slot,
	SchoolScheduleInput Form, string Status, int Invitees);
