using System;
using Volo.Abp;
using Volo.Abp.Domain.Entities;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.HR.ProfessionalManagement;

public class TeacherPilotCohort : TeacherPilotRecord
{
	public Guid AcademicYearId { get; private set; }
	public string Name { get; private set; } = "";
	public DateOnly StartsOn { get; private set; }
	public DateOnly EndsOn { get; private set; }
	public DateOnly CpdStartsOn { get; private set; }
	public DateOnly CpdEndsOn { get; private set; }
	public string GoalPrompt { get; private set; } = "";
	public string GujaratiPrompt { get; private set; } = "";
	public string WorksheetReference { get; private set; } = "";
	public Guid? WorksheetOfficerUserId { get; private set; }

	protected TeacherPilotCohort() { }
	public TeacherPilotCohort(Guid id, Guid tenantId) : base(id, tenantId) { }

	public void Configure(Guid yearId, string name, DateOnly starts, DateOnly ends, DateOnly cpdStarts, DateOnly cpdEnds,
		string? goalPrompt, string? gujaratiPrompt, string? worksheetReference, Guid? officer, bool hasMembers)
	{
		if (yearId == Guid.Empty || starts == default || cpdStarts == default || ends < starts || cpdEnds < cpdStarts)
			throw new BusinessException(TeacherPilotErrors.InvalidInput);
		var reference = Text(worksheetReference, 160, false);
		if (hasMembers && (AcademicYearId != yearId || StartsOn != starts || EndsOn != ends ||
			CpdStartsOn != cpdStarts || CpdEndsOn != cpdEnds || WorksheetReference != reference))
			throw new BusinessException(TeacherPilotErrors.Conflict);

		AcademicYearId = yearId;
		Name = Text(name, 160);
		StartsOn = starts;
		EndsOn = ends;
		CpdStartsOn = cpdStarts;
		CpdEndsOn = cpdEnds;
		GoalPrompt = Text(goalPrompt, 500, false);
		GujaratiPrompt = Text(gujaratiPrompt, 500, false);
		WorksheetReference = reference;
		WorksheetOfficerUserId = officer;
		Revision++;
	}

	public void RegisterEnrollment() => Revision++;
}
