using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;

namespace ShikshaMitra.Communication;

internal sealed class SchoolScheduleState
{
	public SchoolScheduleInput Form { get; set; } = new();
	public List<SchoolScheduleInvitee> Invitees { get; set; } = [];
	public Dictionary<string, SchoolScheduleException> Exceptions { get; set; } = new();
	public Dictionary<string, Dictionary<Guid, SchoolScheduleAnswer>> Responses { get; set; } = new();
	public Dictionary<string, Dictionary<Guid, Dictionary<Guid, SchoolScheduleAnswer>>> ChildRsvpResponses { get; set; } = new();
	public Dictionary<string, string> Resources { get; set; } = new();
	public Dictionary<string, List<SchoolScheduleAttachment>> ResourceFiles { get; set; } = new();
	public Dictionary<string, Guid> Reservations { get; set; } = new();
	public Dictionary<string, SchoolScheduleNotice> Notices { get; set; } = new();
	public DateTime? Cutoff { get; set; }
	public bool Cancelled { get; set; }
	public DateTime? CancelledFrom { get; set; }
	public DateTime? CancelledBefore { get; set; }

	internal static SchoolScheduleState Read(SchoolSchedule entry)
	{
		var state = JsonSerializer.Deserialize<SchoolScheduleState>(entry.Details)!;
		state.PreserveLegacyGuardianAnswers();
		return state;
	}

	internal void Save(SchoolSchedule entry, bool scheduled = true)
	{
		Form.Version = null;
		var users = Invitees.Concat(Exceptions.Values.SelectMany(item => item.Invitees ?? []))
			.Where(item => item.UserId.HasValue).Select(item => item.UserId!.Value).Distinct().ToArray();
		entry.Save(JsonSerializer.Serialize(this), scheduled, users, Form.CoOrganizerIds.Distinct().Where(id => id != entry.OrganizerId).ToArray());
	}

	internal void SaveDeliveryDetails(SchoolSchedule entry) => entry.SaveDeliveryDetails(JsonSerializer.Serialize(this));

	internal IEnumerable<SchoolScheduleSlot> Dates(DateTime through, DateTime? from = null)
	{
		if (Cancelled && Cutoff is null) return [];
		if (Cutoff is { } cutoff && cutoff <= through) through = cutoff.AddDays(-1);
		return SchoolScheduleRecurrence.Expand(Form, SchoolScheduleRecurrence.GetZone(Form.TimeZone), through, from)
			.Where(date => !Exceptions.TryGetValue(date.Key, out var exception) || !exception.Cancelled)
			.Select(date => Exceptions.TryGetValue(date.Key, out var exception) && exception.Date is not null ? exception.Date : date);
	}

	internal bool AllOccurrencesCancelled() => Cutoff is null && Form.StartLocal is { } start &&
		Exceptions.Values.Any(item => item.Cancelled) && !Dates(start.AddYears(10)).Any();

	internal SchoolScheduleSlot? Occurrence(string key)
	{
		if (!DateTime.TryParseExact(key, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) || date.Year is < 1900 or > 9900)
			return null;
		return Dates(date, date).FirstOrDefault();
	}

	internal IEnumerable<(SchoolScheduleSlot Slot, bool Cancelled)> CalendarDates(DateTimeOffset from, DateTimeOffset to,
		bool includeCancelled, DateTime? latestDate = null)
	{
		if (Form.StartLocal is not { } start || Form.EndLocal is not { } end) yield break;
		var zone = SchoolScheduleRecurrence.GetZone(Form.TimeZone);
		// Include multi-day occurrences starting before the window, with one day of slack for zone changes.
		var durationDays = Math.Max(0, (end.Date - start.Date).Days) + (Form.AllDay ? 1 : 0);
		var earliest = TimeZoneInfo.ConvertTime(from, zone).Date;
		earliest = earliest.AddDays(-Math.Min(durationDays + 1, Math.Max(0, (earliest - start.Date).Days)));
		var through = TimeZoneInfo.ConvertTime(to, zone).Date;
		if (latestDate is { } latest && through > latest.Date) through = latest.Date;
		// Only widen the original-key range for moved occurrences that overlap the requested window.
		foreach (var (key, exception) in Exceptions)
		{
			if (exception.Date is not { } slot || slot.End <= from || slot.Start >= to ||
				!DateTime.TryParseExact(key, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) continue;
			if (date < earliest) earliest = date;
			if (date > through) through = date;
		}
		foreach (var original in SchoolScheduleRecurrence.Expand(Form, zone, through, earliest))
		{
			if (CalendarSlot(original) is { } item && (includeCancelled || !item.Cancelled) && item.Slot.End > from && item.Slot.Start < to)
				yield return item;
		}
	}

	internal (SchoolScheduleSlot Slot, bool Cancelled)? CalendarOccurrence(string key)
	{
		if (!DateTime.TryParseExact(key, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) || date.Year is < 1900 or > 9900)
			return null;
		var zone = SchoolScheduleRecurrence.GetZone(Form.TimeZone);
		var original = SchoolScheduleRecurrence.Expand(Form, zone, date, date).FirstOrDefault();
		return original is null ? null : CalendarSlot(original);
	}

	private (SchoolScheduleSlot Slot, bool Cancelled)? CalendarSlot(SchoolScheduleSlot original)
	{
		Exceptions.TryGetValue(original.Key, out var exception);
		var originalDate = DateTime.ParseExact(original.Key, "yyyy-MM-dd", CultureInfo.InvariantCulture);
		var cancelled = exception?.Cancelled == true || Cancelled && Cutoff is null;
		if (Cutoff is { } cutoff && originalDate >= cutoff)
		{
			// Older records share the cutoff for both series edits and cancellation. Only a known cancellation
			// or a terminal cancelled series is displayed beyond its cutoff; a replaced series is not duplicated.
			var terminalException = Cancelled &&
				Exceptions.GetValueOrDefault(SchoolScheduleRecurrence.Key(cutoff))?.Cancelled == true;
			var cancelledRange = CancelledFrom is { } from
				? originalDate >= from && (CancelledBefore is null || originalDate < CancelledBefore)
				: Cancelled && !terminalException;
			if (!cancelledRange && !(terminalException && cancelled)) return null;
			cancelled = true;
		}
		return (exception?.Date ?? original, cancelled);
	}

	internal List<SchoolScheduleInvitee> AudienceFor(string? key) => key is not null && Exceptions.TryGetValue(key, out var exception)
		? exception.Invitees ?? Invitees : Invitees;

	internal SchoolScheduleAnswer? AnswerFor(string? key, Guid userId)
	{
		if (key is not null && Responses.TryGetValue(key, out var answers) && answers.TryGetValue(userId, out var answer)) return answer;
		return Responses.TryGetValue("series", out var series) && series.TryGetValue(userId, out var general) ? general : null;
	}

	internal SchoolScheduleAnswer? ChildAnswerFor(string? key, SchoolScheduleInvitee invitee, Guid studentId)
	{
		if (invitee.UserId is not { } userId) return null;
		if (key is not null && ChildRsvpResponses.TryGetValue(key, out var occurrence) &&
			occurrence.TryGetValue(userId, out var children) && children.TryGetValue(studentId, out var answer)) return answer;
		return ChildRsvpResponses.TryGetValue("series", out var series) && series.TryGetValue(userId, out var seriesChildren) &&
			seriesChildren.TryGetValue(studentId, out var seriesAnswer) ? seriesAnswer : null;
	}

	internal bool SetChildAnswer(string key, Guid userId, Guid studentId, string response)
	{
		if (!ChildRsvpResponses.TryGetValue(key, out var occurrence)) ChildRsvpResponses[key] = occurrence = new();
		if (!occurrence.TryGetValue(userId, out var children)) occurrence[userId] = children = new();
		var answer = new SchoolScheduleAnswer(response, 0);
		if (children.TryGetValue(studentId, out var previous) && previous == answer) return false;
		children[studentId] = answer;
		return true;
	}

	private void PreserveLegacyGuardianAnswers()
	{
		foreach (var (key, answers) in Responses)
		{
			foreach (var (userId, answer) in answers.ToArray())
			{
				if (answer.Response is not ("Accepted" or "Tentative" or "Declined")) continue;
				var invitee = AudienceFor(key).FirstOrDefault(item => item.UserId == userId && item.PortalAccountType == "guardian");
				if (invitee?.PortalStudentId is not { } child) continue;
				// The old snapshot identifies exactly one child. Do not assign that answer to a sibling.
				if (ChildRsvpResponses.GetValueOrDefault(key)?.GetValueOrDefault(userId)?.ContainsKey(child) != true)
					SetChildAnswer(key, userId, child, answer.Response);
				answers.Remove(userId);
			}
		}
	}
}

internal sealed record SchoolScheduleException(bool Cancelled, SchoolScheduleSlot? Date = null,
	SchoolScheduleInput? Form = null, List<SchoolScheduleInvitee>? Invitees = null);
internal sealed record SchoolScheduleAnswer(string Response, int Guests);
