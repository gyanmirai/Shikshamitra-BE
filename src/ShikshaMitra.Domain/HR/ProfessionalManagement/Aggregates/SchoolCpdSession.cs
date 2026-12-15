using System;
using Volo.Abp;

namespace ShikshaMitra.HR.ProfessionalManagement;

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
