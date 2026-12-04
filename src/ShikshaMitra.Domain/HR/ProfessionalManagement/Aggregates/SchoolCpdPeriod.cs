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
