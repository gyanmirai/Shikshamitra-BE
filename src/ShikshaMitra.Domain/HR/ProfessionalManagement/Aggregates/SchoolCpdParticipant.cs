using System;
using Volo.Abp;

namespace ShikshaMitra.HR.ProfessionalManagement;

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
