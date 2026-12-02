using System;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Volo.Abp;

namespace ShikshaMitra.HR.ProfessionalManagement;

public class TeacherCpdClaim : TeacherPilotRecord
{
	public Guid? MemberId { get; private set; }
	public Guid? EmployeeId { get; private set; }
	public Guid? PeriodId { get; private set; }
	public Guid? SessionId { get; private set; }
	public Guid? RecordedBy { get; private set; }
	public SchoolCpdEntryOrigin EntryOrigin { get; private set; }
	public bool RosterEvidenceCoversAttendee { get; private set; }
	public bool DutyNominee { get; private set; }
	public bool? SubjectSpecific { get; private set; }
	public string ClassificationReference { get; private set; } = "";
	public string Activity { get; private set; } = "";
	public string Provider { get; private set; } = "";
	public string SessionReference { get; private set; } = "";
	public string SessionKey { get; private set; } = "";
	public DateOnly CompletedOn { get; private set; }
	public TeacherCpdKind Kind { get; private set; }
	public TeacherCpdMode Mode { get; private set; }
	public int? ClaimedAttendanceMinutes { get; private set; }
	public TeacherCpdStatus Status { get; private set; }
	public Guid? CurrentDecisionId { get; private set; }

	protected TeacherCpdClaim() { }
	public TeacherCpdClaim(Guid id, Guid tenantId, Guid memberId) : base(id, tenantId) => MemberId = memberId;

	public TeacherCpdClaim(Guid id, Guid tenantId, Guid employeeId, SchoolCpdPeriod period, SchoolCpdSession session,
		Guid recorder, SchoolCpdEntryOrigin origin, bool rosterEvidenceCoversAttendee, bool dutyNominee, bool? subjectSpecific,
		string? classificationReference) : base(id, tenantId)
	{
		EmployeeId = employeeId;
		PeriodId = period.Id;
		SessionId = session.Id;
		RecordedBy = recorder;
		EntryOrigin = origin;
		RosterEvidenceCoversAttendee = rosterEvidenceCoversAttendee;
		DutyNominee = dutyNominee;
		SubjectSpecific = subjectSpecific;
		ClassificationReference = SchoolCpdSession.ValidateReference(classificationReference);
		if (dutyNominee && (!period.IsCbse || string.IsNullOrWhiteSpace(session.NominationReference)))
			throw new BusinessException(TeacherPilotErrors.InvalidInput);
	}

	public void AttributeLegacy(Guid employeeId, SchoolCpdPeriod period)
	{
		if (MemberId is null || PeriodId.HasValue || !period.Contains(CompletedOn))
			throw new BusinessException(TeacherPilotErrors.Conflict);
		EmployeeId = employeeId;
		PeriodId = period.Id;
		Revision++;
	}

	public void SetClassification(bool? subjectSpecific, string? reference)
	{
		SubjectSpecific = subjectSpecific;
		ClassificationReference = SchoolCpdSession.ValidateReference(reference);
	}

	public void ReplaceOwnEvidence(SchoolCpdSession session, Guid actor)
	{
		if (Status != TeacherCpdStatus.NeedsCorrection || RosterEvidenceCoversAttendee || DutyNominee ||
			(RecordedBy.HasValue && RecordedBy.Value != actor))
			throw new BusinessException(TeacherPilotErrors.Conflict);
		SessionId = session.Id;
		RecordedBy = actor;
	}

	public void CorrectRecordedEvidence(SchoolCpdSession session, Guid actor)
	{
		if (Status != TeacherCpdStatus.NeedsCorrection || RecordedBy != actor)
			throw new BusinessException(TeacherPilotErrors.Conflict);
		SessionId = session.Id;
		RosterEvidenceCoversAttendee = false;
		Submit();
	}

	public void Edit(string? activity, string? provider, string? sessionReference, DateOnly date, TeacherCpdKind kind, TeacherCpdMode mode, int? minutes)
	{
		if (Status is not (TeacherCpdStatus.Draft or TeacherCpdStatus.NeedsCorrection))
			throw new BusinessException(TeacherPilotErrors.Conflict);
		if (!Enum.IsDefined(kind) || !Enum.IsDefined(mode) || date == default ||
			(kind == TeacherCpdKind.Attendance && (mode == TeacherCpdMode.Contribution || minutes is null or < 1 or > 30000)) ||
			(kind == TeacherCpdKind.PrescribedContribution && (mode != TeacherCpdMode.Contribution || minutes.HasValue)))
			throw new BusinessException(TeacherPilotErrors.InvalidInput);

		Activity = Text(activity, 160);
		Provider = Text(provider, 160);
		SessionReference = Text(sessionReference, 160, false);
		CompletedOn = date;
		Kind = kind;
		Mode = mode;
		ClaimedAttendanceMinutes = minutes;
		var sessionIdentity = SessionReference.Length == 0 ? Activity : SessionReference;
		var key = string.Join("\n", Provider.ToUpperInvariant(), date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), sessionIdentity.ToUpperInvariant());
		SessionKey = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
		Revision++;
	}

	public void Submit()
	{
		if (Revision == 0 || Status is not (TeacherCpdStatus.Draft or TeacherCpdStatus.NeedsCorrection))
			throw new BusinessException(TeacherPilotErrors.Conflict);
		Status = TeacherCpdStatus.Submitted;
		Revision++;
	}

	public TeacherCpdVerification Decide(Guid decisionId, Guid actorId, DateTimeOffset now, TeacherCpdStatus decision,
		int? verifiedAttendance, int credit, TeacherCpdChannel? channel, TeacherCpdDomain? domain,
		string? profileReference, string? note, string? evidenceReference)
	{
		var submittedDecision = Status == TeacherCpdStatus.Submitted &&
			decision is TeacherCpdStatus.Verified or TeacherCpdStatus.NeedsCorrection or TeacherCpdStatus.Rejected;
		var correction = (Status is TeacherCpdStatus.Verified or TeacherCpdStatus.Reversed) &&
			decision is TeacherCpdStatus.Verified or TeacherCpdStatus.Reversed;
		if (!submittedDecision && !correction) throw new BusinessException(TeacherPilotErrors.Conflict);
		var verified = decision == TeacherCpdStatus.Verified;
		if (verified && (credit < 1 || credit > 30000 || !channel.HasValue || !Enum.IsDefined(channel.Value) ||
			(domain.HasValue ? !Enum.IsDefined(domain.Value) : !PeriodId.HasValue || channel != TeacherCpdChannel.LocalOnly) ||
			(Kind == TeacherCpdKind.Attendance && (verifiedAttendance is null or > 30000 || verifiedAttendance.Value < credit)) ||
			(Kind == TeacherCpdKind.PrescribedContribution && verifiedAttendance.HasValue)))
			throw new BusinessException(TeacherPilotErrors.InvalidInput);
		if (!verified && (credit != 0 || verifiedAttendance.HasValue || channel.HasValue || domain.HasValue))
			throw new BusinessException(TeacherPilotErrors.InvalidInput);
		var reference = Text(profileReference, 160, verified);
		var decisionNote = Text(note, 2000);
		var evidence = Text(evidenceReference, 160, false);
		if (evidence.Contains("://", StringComparison.Ordinal) || evidence.StartsWith("www.", StringComparison.OrdinalIgnoreCase))
			throw new BusinessException(TeacherPilotErrors.InvalidInput);
		var prior = CurrentDecisionId;
		Status = decision;
		Revision++;
		CurrentDecisionId = decisionId;
		return new TeacherCpdVerification(decisionId, TenantId!.Value, Id, Revision, prior, actorId, now, decision,
			verifiedAttendance, credit, channel, domain, reference, decisionNote, evidence);
	}
}

public class TeacherCpdVerification : TeacherPilotRecord
{
	public Guid ClaimId { get; private set; }
	public Guid? SupersedesId { get; private set; }
	public Guid DecidedBy { get; private set; }
	public DateTimeOffset DecidedAt { get; private set; }
	public TeacherCpdStatus Decision { get; private set; }
	public int? VerifiedAttendanceMinutes { get; private set; }
	public int CreditedMinutes { get; private set; }
	public TeacherCpdChannel? Channel { get; private set; }
	public TeacherCpdDomain? Domain { get; private set; }
	public string ProfileReference { get; private set; } = "";
	public string Note { get; private set; } = "";
	public string EvidenceReference { get; private set; } = "";

	protected TeacherCpdVerification() { }
	internal TeacherCpdVerification(Guid id, Guid tenant, Guid claimId, int revision, Guid? supersedesId, Guid actor,
		DateTimeOffset now, TeacherCpdStatus decision, int? attendance, int credit, TeacherCpdChannel? channel,
		TeacherCpdDomain? domain, string profileReference, string note, string evidenceReference) : base(id, tenant)
	{
		ClaimId = claimId;
		Revision = revision;
		SupersedesId = supersedesId;
		DecidedBy = actor;
		DecidedAt = now;
		Decision = decision;
		VerifiedAttendanceMinutes = attendance;
		CreditedMinutes = credit;
		Channel = channel;
		Domain = domain;
		ProfileReference = profileReference;
		Note = note;
		EvidenceReference = evidenceReference;
	}
}
