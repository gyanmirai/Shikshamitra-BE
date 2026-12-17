using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.HR.Employees;
using Volo.Abp;
using Volo.Abp.Authorization;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;
using Permissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR.TeacherPerformancePilot;

namespace ShikshaMitra.HR.ProfessionalManagement;

public partial class SchoolCpdAppService
{
	public async Task<SchoolCpdRosterResult> PreviewRosterAsync(SchoolCpdRosterInput input)
	{
		var actor = await RequireAsync(Permissions.CpdRecord);
		var prepared = await PrepareRosterAsync(actor, input);
		return new(null, prepared.Rows.Select(x => Outcome(x.Attendee, x.Status)).ToList());
	}

	[UnitOfWork(true)]
	public async Task<SchoolCpdRosterResult> RecordRosterAsync(SchoolCpdRosterInput input)
	{
		var actor = await RequireAsync(Permissions.CpdRecord, writing: true);
		var replay = await FindReceiptAsync(actor, input.RequestId, "school-cpd-roster", input);
		if (replay is not null)
		{
			var saved = await sessions.FindAsync(x => x.TenantId == actor.Tenant && x.Id == replay.ResourceId) ??
				throw new EntityNotFoundException(typeof(SchoolCpdSession));
			return JsonSerializer.Deserialize<SchoolCpdRosterResult>(saved.RosterOutcomeJson)
				?? throw new BusinessException(TeacherPilotErrors.Conflict);
		}
		var prepared = await PrepareRosterAsync(actor, input);
		var outcomes = new List<SchoolCpdRosterOutcome>();
		foreach (var row in prepared.Rows)
		{
			if (row.Claim is not { } claim)
			{
				outcomes.Add(Outcome(row.Attendee, row.Status));
				continue;
			}
			if (row.Status == "ReadyToAttest")
			{
				var period = row.Period!;
				var actualMinutes = claim.ClaimedAttendanceMinutes!.Value;
				var decision = claim.Decide(GuidGenerator.Create(), actor.User, new DateTimeOffset(Clock.Now.ToUniversalTime()), TeacherCpdStatus.Verified,
					actualMinutes, actualMinutes, period.IsCbse ? TeacherCpdChannel.SchoolComplex : TeacherCpdChannel.LocalOnly,
					period.IsCbse ? row.Attendee.Domain : null, period.PolicyReference, "Signed roster confirmed by the school.", null);
				await decisions.InsertAsync(decision);
			}
			await claims.InsertAsync(claim);
			outcomes.Add(Outcome(row.Attendee, row.Status == "ReadyToAttest" ? "Attested" : "PendingReview", claim.Id));
		}
		var result = new SchoolCpdRosterResult(prepared.Session.Id, outcomes);
		prepared.Session.RecordRosterOutcome(JsonSerializer.Serialize(result));
		await sessions.InsertAsync(prepared.Session);
		await SaveReceiptAsync(actor, input.RequestId, "school-cpd-roster", input, prepared.Session);
		return result;
	}

	private async Task<PreparedRoster> PrepareRosterAsync(Actor actor, SchoolCpdRosterInput input)
	{
		if (input.Attendees is null || input.Attendees.Count is < 1 or > 250 ||
			input.Attendees.Any(x => x is null) || (!input.SchoolRun && input.Attendees.Count != 1) ||
			(input.SchoolRun && input.Kind != TeacherCpdKind.Attendance) ||
			input.Attendees.GroupBy(x => x.EmployeeId).Any(x => x.Count() > 1))
			throw new BusinessException(TeacherPilotErrors.InvalidInput);
		var session = new SchoolCpdSession(GuidGenerator.Create(), actor.Tenant, actor.User, new DateTimeOffset(Clock.Now.ToUniversalTime()),
			input.EvidenceReference, input.NominationReference, input.DutyStartsAt, input.DutyEndsAt, input.SchoolRun);
		var ids = input.Attendees.Select(x => x.EmployeeId).ToArray();
		var periodIds = input.Attendees.Select(x => x.PeriodId).Distinct().ToArray();
		var selectedPeriods = (await periods.GetQueryableAsync()).Where(x => x.TenantId == actor.Tenant &&
			Enumerable.Contains(periodIds, x.Id));
		var contexts = (await AsyncExecuter.ToListAsync(selectedPeriods)).ToDictionary(x => x.Id);
		// Reject an unowned period instead of turning it into an employee-matching probe.
		if (contexts.Count != periodIds.Length) throw new EntityNotFoundException(typeof(SchoolCpdPeriod));
		var eligible = from row in await participants.GetQueryableAsync()
			join employee in await employees.GetQueryableAsync() on row.EmployeeId equals employee.Id
			where row.TenantId == actor.Tenant && employee.TenantId == actor.Tenant &&
				Enumerable.Contains(ids, employee.Id) && Enumerable.Contains(periodIds, row.PeriodId) &&
				row.StartsOn <= input.CompletedOn && row.EndsOn >= input.CompletedOn
			select new { row.PeriodId, row.EmployeeId, employee.UserId };
		var population = (await AsyncExecuter.ToListAsync(eligible)).ToDictionary(x => (x.PeriodId, x.EmployeeId));
		var candidates = await GetActivityCandidatesAsync(actor, ids, input.CompletedOn);
		var rows = new List<PreparedRow>();
		foreach (var attendee in input.Attendees)
		{
			var period = contexts[attendee.PeriodId];
			if (!period.Contains(input.CompletedOn) || !population.TryGetValue((period.Id, attendee.EmployeeId), out var participant))
			{
				rows.Add(new(attendee, null, null, "OutsidePopulation"));
				continue;
			}
			var claim = new TeacherCpdClaim(GuidGenerator.Create(), actor.Tenant, attendee.EmployeeId, period, session,
				actor.User, input.SchoolRun ? SchoolCpdEntryOrigin.SchoolRoster : SchoolCpdEntryOrigin.CoordinatorExternal,
				input.SchoolRun && attendee.RosterEvidenceCoversAttendee, attendee.DutyNominee,
				attendee.SubjectSpecific, attendee.ClassificationReference);
			if (attendee.ActualMinutes.HasValue && (!input.SchoolRun || attendee.ActualMinutes > input.Minutes))
				throw new BusinessException(TeacherPilotErrors.InvalidInput, message: "Attendee minutes cannot exceed the session duration.");
			SetActivity(claim, input, attendee.ActualMinutes);
			claim.Submit();
			var matches = candidates.Where(x => x.EmployeeId == attendee.EmployeeId).ToList();
			if (matches.Any(x => HasSameIdentity(x, claim)))
			{
				rows.Add(new(attendee, null, null, "Duplicate"));
				continue;
			}
			var possibleDuplicate = matches.Any(x => LooksSimilar(x, claim));
			if (possibleDuplicate && (!attendee.ConfirmDistinctEvent || claim.SessionReference.Length == 0))
			{
				rows.Add(new(attendee, null, null, "PossibleDuplicate"));
				continue;
			}
			var canAttest = input.SchoolRun && period.AcceptSignedRoster && claim.RosterEvidenceCoversAttendee &&
				session.EvidenceReference.Length > 0 && participant.UserId != actor.User &&
				HasClassification(period, claim, attendee.Domain) && !possibleDuplicate;
			rows.Add(new(attendee, period, claim, canAttest ? "ReadyToAttest" : "PendingReview"));
		}
		return new(session, rows);
	}

	private async Task<List<ActivityCandidate>> GetActivityCandidatesAsync(Actor actor, Guid[] ids, DateOnly date)
	{
		var query = from claim in await claims.GetQueryableAsync()
			join member in await legacyMembers.GetQueryableAsync() on claim.MemberId equals (Guid?)member.Id into legacy
			from member in legacy.DefaultIfEmpty()
			let employee = claim.EmployeeId ?? (member == null ? Guid.Empty : member.TeacherEmployeeId)
			where claim.TenantId == actor.Tenant && (member == null || member.TenantId == actor.Tenant) &&
				claim.CompletedOn == date && Enumerable.Contains(ids, employee) &&
				claim.Status != TeacherCpdStatus.Draft && claim.Status != TeacherCpdStatus.Rejected && claim.Status != TeacherCpdStatus.Reversed
			select new ActivityCandidate(employee, claim.Id, claim.Status, claim.SessionKey, claim.Activity, claim.Provider, claim.SessionReference);
		return await AsyncExecuter.ToListAsync(query);
	}

	private static bool HasSameIdentity(ActivityCandidate existing, TeacherCpdClaim claim) =>
		string.Equals(existing.SessionKey, claim.SessionKey, StringComparison.Ordinal);

	private static bool LooksSimilar(ActivityCandidate existing, TeacherCpdClaim claim) =>
		(existing.SessionReference.Length == 0 || claim.SessionReference.Length == 0) &&
		string.Equals(existing.Activity, claim.Activity, StringComparison.OrdinalIgnoreCase) &&
		string.Equals(existing.Provider, claim.Provider, StringComparison.OrdinalIgnoreCase);

	private static bool HasClassification(SchoolCpdPeriod period, TeacherCpdClaim claim, TeacherCpdDomain? domain) =>
		(!period.IsCbse || (domain.HasValue && Enum.IsDefined(domain.Value) &&
			(domain != TeacherCpdDomain.KnowledgeAndPractice || claim.SubjectSpecific.HasValue))) &&
		(claim.Kind != TeacherCpdKind.PrescribedContribution || claim.ClassificationReference.Length > 0);

	private static SchoolCpdRosterOutcome Outcome(SchoolCpdAttendeeInput attendee, string status, Guid? claimId = null) =>
		new(attendee.EmployeeId, attendee.PeriodId, status, claimId);

	private void SetActivity(TeacherCpdClaim claim, SchoolCpdActivityInput input, int? actualMinutes = null)
	{
		var today = DateOnly.FromDateTime(new DateTimeOffset(Clock.Now.ToUniversalTime()).ToOffset(TimeSpan.FromMinutes(330)).DateTime);
		if (input.CompletedOn > today) throw new BusinessException(TeacherPilotErrors.InvalidInput);
		claim.Edit(input.Activity, input.Provider, input.SessionReference, input.CompletedOn, input.Kind, input.Mode, actualMinutes ?? input.Minutes);
	}

	private async Task<TeacherPilotCommandReceipt?> FindReceiptAsync(Actor actor, Guid key, string operation, object input)
	{
		if (key == Guid.Empty) throw new BusinessException(TeacherPilotErrors.InvalidInput);
		var receipt = await receipts.FindAsync(x => x.TenantId == actor.Tenant && x.ActorId == actor.User && x.RequestId == key);
		if (receipt is not null && !string.Equals(receipt.Digest, Digest(operation, input), StringComparison.Ordinal))
			throw new BusinessException(TeacherPilotErrors.Conflict);
		return receipt;
	}

	private Task SaveReceiptAsync(Actor actor, Guid key, string operation, object input, TeacherPilotRecord record) =>
		receipts.InsertAsync(new TeacherPilotCommandReceipt(GuidGenerator.Create(), actor.Tenant, actor.User, key,
			Digest(operation, input), record.Id, record.Revision, new DateTimeOffset(Clock.Now.ToUniversalTime())));

	private static string Digest(string operation, object input) =>
		Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { operation, input })));

	private sealed record PreparedRoster(SchoolCpdSession Session, List<PreparedRow> Rows);
	private sealed record PreparedRow(SchoolCpdAttendeeInput Attendee, SchoolCpdPeriod? Period, TeacherCpdClaim? Claim, string Status);
	private sealed record ActivityCandidate(Guid EmployeeId, Guid ClaimId, TeacherCpdStatus Status, string SessionKey,
		string Activity, string Provider, string SessionReference);
}
