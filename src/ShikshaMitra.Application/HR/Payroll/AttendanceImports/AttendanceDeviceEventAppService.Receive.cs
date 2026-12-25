using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Volo.Abp;

namespace ShikshaMitra.HR.Payroll.AttendanceImports;

public partial class AttendanceDeviceEventAppService
{
	private async Task<(List<AttendanceDeviceEventDto> Receipts, AttendanceDeviceEventDto[] Process)> ReceiveAsync(
		AttendanceDeviceSubmissionDto input, Guid school)
	{
		var provider = input.IntegrationProvider.Trim();
		if (!ValidReference(provider) || input.Events.Count is < 1 or > 100)
			throw new BusinessException(HRErrorCodes.AttendanceImportRowMismatch);
		var zone = (await zones.ReadAsync()).Zone ?? throw new BusinessException(HRErrorCodes.AttendanceTimeZoneUnavailable);
		var actor = CurrentUser.Id!.Value;
		var parsed = input.Events.Select(row => Parse(row, school, actor, provider, zone)).ToList();
		var valid = parsed.OfType<AttendanceDeviceEvent>().ToList();
		var staffIds = valid.Select(x => x.EmployeeId).Distinct().ToArray();
		var events = (await ledger.GetQueryableAsync()).Where(x => x.TenantId == school);
		var (logins, byReference, hasPeer) = await ReadReceiptInputsAsync(school, provider, valid, staffIds, events);
		var mismatched = valid.GroupBy(x => x.ExternalEventId).Where(g => g.Any(x => !x.Matches(g.First())))
			.Select(g => g.Key).ToHashSet();
		var inserts = new List<AttendanceDeviceEvent>();
		var receipts = parsed.Select(item =>
		{
			if (item == null) return Rejected(HRErrorCodes.AttendanceImportRowMismatch);
			if (!logins.TryGetValue(item.EmployeeId, out var login)) return Rejected(HRErrorCodes.EmployeeNotFound);
			if (login == actor) return Rejected(HRErrorCodes.AttendanceSelfActionForbidden);
			if (mismatched.Contains(item.ExternalEventId)) return Rejected(HRErrorCodes.AttendanceIntegrationConflict);
			if (byReference.TryGetValue(item.ExternalEventId, out var prior))
				return prior.Matches(item) ? ToDto(prior) : Rejected(HRErrorCodes.AttendanceIntegrationConflict);
			if (item.OccurredAt > Clock.Now.ToUniversalTime())
				return Rejected(HRErrorCodes.TakeAttendanceFutureDateNotAllowed);
			byReference.Add(item.ExternalEventId, item);
			inserts.Add(item);
			return ToDto(item);
		}).ToList();
		// Only the batch peer query needs the new rows before the receipt transaction commits.
		if (inserts.Count > 0) await ledger.InsertManyAsync(inserts, autoSave: !hasPeer.HasValue);

		// A feeder often sends hundreds of single arrivals. Only revisit days with at least two events.
		var pending = receipts.Where(x => x.Status == AttendanceDeviceEvent.Pending).ToList();
		if (pending.Count == 0) return (receipts, []);
		if (hasPeer.HasValue) return (receipts, hasPeer.Value ? [pending.Single()] : []);
		var dates = pending.Select(x => x.AttendanceDate!.Value).Distinct().ToArray();
		var days = await AsyncExecuter.ToListAsync(events.Where(x =>
				Enumerable.Contains(staffIds, x.EmployeeId) && Enumerable.Contains(dates, x.AttendanceDate))
			.GroupBy(x => new { x.EmployeeId, x.AttendanceDate }).Where(g => g.Count() > 1).Select(g => g.Key));
		var ready = days.Select(x => (x.EmployeeId, x.AttendanceDate)).ToHashSet();
		var targets = pending.GroupBy(x => (x.EmployeeId!.Value, x.AttendanceDate!.Value))
			.Where(g => ready.Contains(g.Key)).Select(g => g.First()).ToArray();
		return (receipts, targets);
	}

	private async Task<(Dictionary<Guid, Guid?> Logins, Dictionary<string, AttendanceDeviceEvent> Existing, bool? HasPeer)>
		ReadReceiptInputsAsync(Guid school, string provider, List<AttendanceDeviceEvent> valid, Guid[] staffIds,
			IQueryable<AttendanceDeviceEvent> events)
	{
		var staff = (await employees.GetQueryableAsync()).Where(x => x.TenantId == school);
		if (valid is [var punch])
		{
			// The school lock covers this read and the insert. A retry keeps its original school date.
			var reference = punch.ExternalEventId;
			var matches = events.Where(x => x.IntegrationProvider == provider && x.ExternalEventId == reference);
			var row = await AsyncExecuter.SingleOrDefaultAsync(
				from employee in staff
				where employee.Id == punch.EmployeeId
				from prior in matches.DefaultIfEmpty()
				select new
				{
					employee.UserId, Prior = prior,
					HasPeer = events.Any(x => x.EmployeeId == employee.Id &&
						x.AttendanceDate == (prior == null ? punch.AttendanceDate : prior.AttendanceDate) &&
						(x.IntegrationProvider != provider || x.ExternalEventId != reference))
				});
			if (row == null) return ([], [], false);
			var existing = new Dictionary<string, AttendanceDeviceEvent>(StringComparer.Ordinal);
			if (row.Prior != null) existing.Add(reference, row.Prior);
			return (new() { [punch.EmployeeId] = row.UserId }, existing, row.HasPeer);
		}

		var links = await AsyncExecuter.ToListAsync(staff.Where(x => Enumerable.Contains(staffIds, x.Id))
			.Select(x => new { x.Id, x.UserId }));
		var references = valid.Select(x => x.ExternalEventId).Distinct().ToArray();
		var previous = await AsyncExecuter.ToListAsync(events
			.Where(x => x.IntegrationProvider == provider && Enumerable.Contains(references, x.ExternalEventId)));
		return (links.ToDictionary(x => x.Id, x => x.UserId),
			previous.ToDictionary(x => x.ExternalEventId, StringComparer.Ordinal), null);
	}

	private AttendanceDeviceEvent? Parse(JsonElement row, Guid school, Guid actor, string provider, TimeZoneInfo zone)
	{
		if (row.ValueKind != JsonValueKind.Object || row.EnumerateObject().Take(5).Count() != 4 ||
			!row.TryGetProperty("externalEventId", out var key) || key.ValueKind != JsonValueKind.String ||
			!row.TryGetProperty("employeeId", out var staff) || staff.ValueKind != JsonValueKind.String ||
			!staff.TryGetGuid(out var employeeId) || employeeId == Guid.Empty ||
			!row.TryGetProperty("direction", out var side) || side.ValueKind != JsonValueKind.String ||
			!row.TryGetProperty("occurredAt", out var time) || time.ValueKind != JsonValueKind.String ||
			!time.TryGetDateTimeOffset(out var instant))
			return null;
		var direction = side.GetString();
		var id = key.GetString()!.Trim();
		var stamp = time.GetString()!;
		if (!ValidReference(id) || direction is not ("in" or "out") || stamp.Length < 17 || stamp[10] != 'T' ||
			instant.Ticks % TimeSpan.TicksPerMicrosecond != 0 ||
			(!stamp.EndsWith('Z') && stamp[^6] is not ('+' or '-')))
			return null;
		return new AttendanceDeviceEvent(GuidGenerator.Create(), school, actor, provider, id, employeeId, instant, direction, zone);
	}

	private static bool ValidReference(string value) =>
		value.Length is > 0 and <= 100 && !value.Any(char.IsControl);
}
