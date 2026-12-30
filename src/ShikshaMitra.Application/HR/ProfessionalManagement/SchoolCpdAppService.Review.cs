using System;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Authorization;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;
using Permissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR.TeacherPerformancePilot;

namespace ShikshaMitra.HR.ProfessionalManagement;

public partial class SchoolCpdAppService
{
	[UnitOfWork(true)]
	public async Task CorrectRecordedEvidenceAsync(Guid id, SchoolCpdCorrectionInput input)
	{
		var actor = await RequireAsync(Permissions.CpdRecord, writing: true);
		var claim = await claims.Value.FindAsync(x => x.TenantId == actor.Tenant && x.Id == id && x.PeriodId.HasValue &&
			x.RecordedBy == actor.User) ?? throw new EntityNotFoundException(typeof(TeacherCpdClaim));
		var operation = $"school-cpd-correct-evidence:{id:N}";
		if (await FindReceiptAsync(actor, input.RequestId, operation, input) is not null) return;
		claim.Expect(input.ExpectedRevision);
		var previous = await sessions.Value.FindAsync(x => x.TenantId == actor.Tenant && x.Id == claim.SessionId);
		var session = new SchoolCpdSession(GuidGenerator.Create(), actor.Tenant, actor.User, new DateTimeOffset(Clock.Now.ToUniversalTime()),
			input.EvidenceReference, previous?.NominationReference, previous?.DutyStartsAt, previous?.DutyEndsAt);
		claim.CorrectRecordedEvidence(session, actor.User);
		await sessions.Value.InsertAsync(session);
		await claims.Value.UpdateAsync(claim);
		await SaveReceiptAsync(actor, input.RequestId, operation, input, claim);
	}

	[UnitOfWork(true)]
	public async Task<Guid> SubmitOwnAsync(Guid? id, SchoolCpdOwnClaimInput input)
	{
		var actor = await RequireAsync(Permissions.CpdSelf, own: true, writing: true);
		var employee = actor.EmployeeId!.Value;
		var period = await GetPeriodAsync(actor, input.PeriodId);
		if (!period.AllowOwnClaims || !period.Contains(input.CompletedOn) ||
			!await HasParticipationAsync(actor, period.Id, employee, input.CompletedOn)) throw new AbpAuthorizationException();
		var operation = id.HasValue ? $"school-cpd-resubmit:{id:N}" : "school-cpd-own";
		var replay = await FindReceiptAsync(actor, input.RequestId, operation, input);
		if (replay is not null) return replay.ResourceId;
		var session = new SchoolCpdSession(GuidGenerator.Create(), actor.Tenant, actor.User, new DateTimeOffset(Clock.Now.ToUniversalTime()),
			input.EvidenceReference, null, null, null);
		var claim = id.HasValue
			? await claims.Value.FindAsync(x => x.TenantId == actor.Tenant && x.Id == id && x.EmployeeId == employee &&
				x.PeriodId == period.Id) ?? throw new EntityNotFoundException(typeof(TeacherCpdClaim))
			: new TeacherCpdClaim(GuidGenerator.Create(), actor.Tenant, employee, period, session,
				actor.User, SchoolCpdEntryOrigin.StaffExternal, false, false, null, null);
		claim.Expect(input.ExpectedRevision);
		if (id.HasValue)
		{
			var previous = await sessions.Value.FindAsync(x => x.TenantId == actor.Tenant && x.Id == claim.SessionId);
			if (previous?.SchoolRun == true) throw new AbpAuthorizationException();
			claim.ReplaceOwnEvidence(session, actor.User);
		}
		SetActivity(claim, input, await schoolClock.TodayAsync());
		var candidates = await GetActivityCandidatesAsync(actor, [employee], input.CompletedOn);
		if (candidates.Any(x => x.ClaimId != claim.Id && HasSameIdentity(x, claim)))
			throw new BusinessException(TeacherPilotErrors.Conflict, message: "A training record already matches this activity.");
		claim.Submit();
		await sessions.Value.InsertAsync(session);
		if (id.HasValue) await claims.Value.UpdateAsync(claim);
		else await claims.Value.InsertAsync(claim);
		await SaveReceiptAsync(actor, input.RequestId, operation, input, claim);
		return claim.Id;
	}

	[UnitOfWork(true)]
	public async Task ReviewAsync(Guid id, SchoolCpdReviewInput input)
	{
		var actor = await RequireAsync(Permissions.CpdVerify, writing: true);
		var claim = await claims.Value.FindAsync(x => x.TenantId == actor.Tenant && x.Id == id &&
			x.Status != TeacherCpdStatus.Draft) ??
			throw new EntityNotFoundException(typeof(TeacherCpdClaim));
		var legacy = !claim.PeriodId.HasValue;
		if (legacy && (!actor.Has(Permissions.CpdSetup) || !claim.MemberId.HasValue ||
			input.Decision != TeacherCpdStatus.Reversed))
			throw new AbpAuthorizationException();
		var employeeId = claim.EmployeeId ?? (await legacyMembers.Value.FindAsync(x => x.TenantId == actor.Tenant && x.Id == claim.MemberId))?.TeacherEmployeeId;
		var period = legacy ? null : await GetPeriodAsync(actor, claim.PeriodId!.Value);
		var beneficiary = await employees.FindAsync(x => x.TenantId == actor.Tenant && x.Id == employeeId) ??
			throw new EntityNotFoundException();
		if (beneficiary.UserId == actor.User || claim.RecordedBy == actor.User) throw new AbpAuthorizationException();
		var operation = $"school-cpd-review:{id:N}";
		if (await FindReceiptAsync(actor, input.RequestId, operation, input) is not null) return;
		claim.Expect(input.ExpectedRevision);
		var evidence = SchoolCpdSession.ValidateReference(input.EvidenceReference);
		if (input.Decision == TeacherCpdStatus.Verified && period is not null)
		{
			var source = await sessions.Value.FindAsync(x => x.TenantId == actor.Tenant && x.Id == claim.SessionId);
			var hasSessionEvidence = source is not null && source.EvidenceReference.Length > 0 &&
				(!source.SchoolRun || (period.AcceptSignedRoster && claim.RosterEvidenceCoversAttendee));
			var prior = claim.CurrentDecisionId.HasValue
				? await decisions.Value.FindAsync(x => x.TenantId == actor.Tenant && x.Id == claim.CurrentDecisionId && x.ClaimId == id)
				: null;
			if (evidence.Length == 0 && !hasSessionEvidence) evidence = prior?.EvidenceReference ?? "";
			claim.SetClassification(input.SubjectSpecific ?? claim.SubjectSpecific,
				input.ClassificationReference ?? claim.ClassificationReference);
			if ((evidence.Length == 0 && !hasSessionEvidence) || !HasClassification(period, claim, input.Domain) ||
				(period.IsCbse && !input.Channel.HasValue))
				throw new BusinessException(TeacherPilotErrors.InvalidInput, message: "Add acceptable evidence and a reporting classification.");
			var candidates = await GetActivityCandidatesAsync(actor, [claim.EmployeeId!.Value], claim.CompletedOn);
			if (candidates.Any(x => x.ClaimId != id && x.Status == TeacherCpdStatus.Verified && HasSameIdentity(x, claim)))
				throw new BusinessException(TeacherPilotErrors.Conflict, message: "Another reviewed record already counts this activity.");
		}
		var verified = input.Decision == TeacherCpdStatus.Verified;
		var choice = claim.Decide(GuidGenerator.Create(), actor.User, new DateTimeOffset(Clock.Now.ToUniversalTime()), input.Decision,
			input.VerifiedAttendanceMinutes, input.CreditedMinutes,
			verified && period?.IsCbse == false ? TeacherCpdChannel.LocalOnly : input.Channel,
			verified && period?.IsCbse == false ? null : input.Domain, period?.PolicyReference, input.Note, evidence);
		await decisions.Value.InsertAsync(choice);
		await claims.Value.UpdateAsync(claim);
		await SaveReceiptAsync(actor, input.RequestId, operation, input, claim);
	}

	[UnitOfWork(true)]
	public async Task ReconcileAsync(Guid id, SchoolCpdReconcileInput input)
	{
		var actor = await RequireAsync(Permissions.CpdSetup, writing: true);
		var period = await GetPeriodAsync(actor, input.PeriodId);
		var claim = await claims.Value.FindAsync(x => x.TenantId == actor.Tenant && x.Id == id && x.MemberId.HasValue &&
			x.Status != TeacherCpdStatus.Draft) ??
			throw new EntityNotFoundException(typeof(TeacherCpdClaim));
		if (claim.PeriodId == period.Id) return;
		claim.Expect(input.ExpectedRevision);
		var member = await legacyMembers.Value.FindAsync(x => x.TenantId == actor.Tenant && x.Id == claim.MemberId) ??
			throw new EntityNotFoundException(typeof(TeacherPilotMember));
		var sameYear = await legacyCohorts.Value.AnyAsync(x => x.TenantId == actor.Tenant && x.Id == member.CohortId &&
			x.AcademicYearId == period.AcademicYearId);
		if (!sameYear || !period.Contains(claim.CompletedOn) ||
			!await HasParticipationAsync(actor, period.Id, member.TeacherEmployeeId, claim.CompletedOn))
			throw new BusinessException(TeacherPilotErrors.InvalidInput, message: "The period and employee must match the legacy claim.");
		var candidates = await GetActivityCandidatesAsync(actor, [member.TeacherEmployeeId], claim.CompletedOn);
		if (claim.Status == TeacherCpdStatus.Verified &&
			candidates.Any(x => x.ClaimId != id && x.Status == TeacherCpdStatus.Verified && HasSameIdentity(x, claim)))
			throw new BusinessException(TeacherPilotErrors.Conflict, message: "Resolve the verified duplicate before attributing this legacy record.");
		claim.AttributeLegacy(member.TeacherEmployeeId, period);
		await claims.Value.UpdateAsync(claim);
	}

	private Task<bool> HasParticipationAsync(Actor actor, Guid periodId, Guid employeeId, DateOnly date) =>
		participants.Value.AnyAsync(x => x.TenantId == actor.Tenant && x.PeriodId == periodId && x.EmployeeId == employeeId &&
			x.StartsOn <= date && x.EndsOn >= date);
}
