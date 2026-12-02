using System;
using Volo.Abp;

namespace ShikshaMitra.HR.ProfessionalManagement;

public class SchoolCpdPeriod : TeacherPilotRecord
{
	public Guid AcademicYearId { get; private set; }
	public Guid BoardId { get; private set; }
	public bool IsCbse { get; private set; }
	public DateOnly StartsOn { get; private set; }
	public DateOnly EndsOn { get; private set; }
	public string PolicyReference { get; private set; } = "";
	public bool AcceptSignedRoster { get; private set; }
	public bool AllowOwnClaims { get; private set; }

	protected SchoolCpdPeriod() { }

	public SchoolCpdPeriod(Guid id, Guid tenantId, Guid academicYearId, Guid boardId, bool isCbse,
		DateOnly startsOn, DateOnly endsOn, string policyReference, bool acceptSignedRoster, bool allowOwnClaims)
		: base(id, tenantId)
	{
		if (academicYearId == Guid.Empty || boardId == Guid.Empty || startsOn == default || startsOn > endsOn)
			throw new BusinessException(TeacherPilotErrors.InvalidInput);
		AcademicYearId = academicYearId;
		BoardId = boardId;
		IsCbse = isCbse;
		StartsOn = startsOn;
		EndsOn = endsOn;
		PolicyReference = Text(policyReference, 160);
		AcceptSignedRoster = acceptSignedRoster;
		AllowOwnClaims = allowOwnClaims;
	}

	public bool Contains(DateOnly date) => date >= StartsOn && date <= EndsOn;
}

public class SchoolCpdParticipant : TeacherPilotRecord
{
	public Guid PeriodId { get; private set; }
	public Guid EmployeeId { get; private set; }
	public DateOnly StartsOn { get; private set; }
	public DateOnly EndsOn { get; private set; }
	public Guid RecordedBy { get; private set; }

	protected SchoolCpdParticipant() { }

	public SchoolCpdParticipant(Guid id, Guid tenantId, SchoolCpdPeriod period, Guid employeeId,
		DateOnly startsOn, DateOnly endsOn, Guid recordedBy) : base(id, tenantId)
	{
		if (employeeId == Guid.Empty || recordedBy == Guid.Empty || startsOn > endsOn ||
			!period.Contains(startsOn) || !period.Contains(endsOn))
			throw new BusinessException(TeacherPilotErrors.InvalidInput);
		PeriodId = period.Id;
		EmployeeId = employeeId;
		StartsOn = startsOn;
		EndsOn = endsOn;
		RecordedBy = recordedBy;
	}

	public void UpdateDates(SchoolCpdPeriod period, DateOnly startsOn, DateOnly endsOn, Guid actor)
	{
		if (startsOn > endsOn || !period.Contains(startsOn) || !period.Contains(endsOn))
			throw new BusinessException(TeacherPilotErrors.InvalidInput);
		StartsOn = startsOn;
		EndsOn = endsOn;
		RecordedBy = actor;
		Revision++;
	}
}

public class SchoolCpdSession : TeacherPilotRecord
{
	public string EvidenceReference { get; private set; } = "";
	public Guid RecordedBy { get; private set; }
	public DateTimeOffset RecordedAt { get; private set; }
	public string NominationReference { get; private set; } = "";
	public DateTimeOffset? DutyStartsAt { get; private set; }
	public DateTimeOffset? DutyEndsAt { get; private set; }
	public string RosterOutcomeJson { get; private set; } = "";
	public bool SchoolRun { get; private set; }

	protected SchoolCpdSession() { }

	public SchoolCpdSession(Guid id, Guid tenantId, Guid actor, DateTimeOffset recordedAt,
		string? evidence, string? nomination, DateTimeOffset? dutyStartsAt, DateTimeOffset? dutyEndsAt, bool schoolRun = false)
		: base(id, tenantId)
	{
		EvidenceReference = ValidateReference(evidence);
		NominationReference = ValidateReference(nomination);
		if ((NominationReference.Length > 0) != (dutyStartsAt.HasValue && dutyEndsAt.HasValue) ||
			dutyStartsAt.HasValue != dutyEndsAt.HasValue || dutyStartsAt >= dutyEndsAt)
			throw new BusinessException(TeacherPilotErrors.InvalidInput);
		RecordedBy = actor;
		RecordedAt = recordedAt;
		DutyStartsAt = dutyStartsAt?.ToUniversalTime();
		DutyEndsAt = dutyEndsAt?.ToUniversalTime();
		SchoolRun = schoolRun;
	}

	public static string ValidateReference(string? value)
	{
		var reference = Text(value, 160, false);
		if (reference.Contains("://", StringComparison.Ordinal) ||
			reference.StartsWith("www.", StringComparison.OrdinalIgnoreCase))
			throw new BusinessException(TeacherPilotErrors.InvalidInput);
		return reference;
	}

	public void RecordRosterOutcome(string outcome) => RosterOutcomeJson = outcome;
}
