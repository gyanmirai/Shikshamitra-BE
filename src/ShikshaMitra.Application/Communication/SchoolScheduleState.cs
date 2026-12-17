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
	public Dictionary<string, string> Resources { get; set; } = new();
	public Dictionary<string, List<SchoolScheduleAttachment>> ResourceFiles { get; set; } = new();
	public Dictionary<string, Guid> Reservations { get; set; } = new();
	public Dictionary<string, SchoolScheduleNotice> Notices { get; set; } = new();
	public DateTime? Cutoff { get; set; }
	public bool Cancelled { get; set; }

	internal static SchoolScheduleState Read(SchoolSchedule entry) => JsonSerializer.Deserialize<SchoolScheduleState>(entry.Details)!;

	internal void Save(SchoolSchedule entry, bool scheduled = true)
	{
		Form.Version = null;
		var users = Invitees.Concat(Exceptions.Values.SelectMany(item => item.Invitees ?? []))
			.Where(item => item.UserId.HasValue).Select(item => item.UserId!.Value).Distinct().ToArray();
		entry.Save(JsonSerializer.Serialize(this), scheduled, users, Form.CoOrganizerIds.Distinct().Where(id => id != entry.OrganizerId).ToArray());
	}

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

	internal List<SchoolScheduleInvitee> AudienceFor(string? key) => key is not null && Exceptions.TryGetValue(key, out var exception)
		? exception.Invitees ?? Invitees : Invitees;

	internal SchoolScheduleAnswer? AnswerFor(string? key, Guid userId)
	{
		if (key is not null && Responses.TryGetValue(key, out var answers) && answers.TryGetValue(userId, out var answer)) return answer;
		return Responses.TryGetValue("series", out var series) && series.TryGetValue(userId, out var general) ? general : null;
	}
}

internal sealed record SchoolScheduleException(bool Cancelled, SchoolScheduleSlot? Date = null,
	SchoolScheduleInput? Form = null, List<SchoolScheduleInvitee>? Invitees = null);
internal sealed record SchoolScheduleAnswer(string Response, int Guests);
