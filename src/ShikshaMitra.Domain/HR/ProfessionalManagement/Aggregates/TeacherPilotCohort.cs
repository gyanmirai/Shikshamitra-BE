using System;
using Volo.Abp;
using Volo.Abp.Domain.Entities;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.HR.ProfessionalManagement;

public abstract class TeacherPilotRecord : BasicAggregateRoot<Guid>, IMultiTenant
{
	public Guid? TenantId { get; private set; }
	public int Revision { get; protected set; }

	protected TeacherPilotRecord() { }
	protected TeacherPilotRecord(Guid id, Guid tenantId) : base(id) => TenantId = tenantId;

	public void Expect(int revision)
	{
		if (revision != Revision) throw new BusinessException(TeacherPilotErrors.Conflict);
	}

	protected static string Text(string? value, int max, bool required = true)
	{
		var trimmed = value?.Trim() ?? "";
		if (trimmed.Length > max || (required && trimmed.Length == 0))
			throw new BusinessException(TeacherPilotErrors.InvalidInput);
		return trimmed;
	}
}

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

public class TeacherPilotMember : TeacherPilotRecord
{
	public Guid CohortId { get; private set; }
	public Guid TeacherEmployeeId { get; private set; }
	public Guid MentorEmployeeId { get; private set; }
	public int MentorRevision { get; private set; }
	public int CohortRevision { get; private set; }
	public string GoalPrompt { get; private set; } = "";
	public string GujaratiPrompt { get; private set; } = "";
	public bool Closed { get; private set; }
	public string AssignmentReason { get; private set; } = "";

	protected TeacherPilotMember() { }
	public TeacherPilotMember(Guid id, Guid tenantId, TeacherPilotCohort cohort, Guid teacher, Guid mentor) : base(id, tenantId)
	{
		if (teacher == mentor || teacher == Guid.Empty || mentor == Guid.Empty)
			throw new BusinessException(TeacherPilotErrors.InvalidInput);
		CohortId = cohort.Id;
		TeacherEmployeeId = teacher;
		MentorEmployeeId = mentor;
		CohortRevision = cohort.Revision;
		GoalPrompt = cohort.GoalPrompt;
		GujaratiPrompt = cohort.GujaratiPrompt;
		MentorRevision = 1;
		Revision = 1;
	}

	public void Reassign(Guid mentor, string? reason)
	{
		if (Closed || mentor == TeacherEmployeeId || mentor == MentorEmployeeId || mentor == Guid.Empty)
			throw new BusinessException(TeacherPilotErrors.InvalidInput);
		MentorEmployeeId = mentor;
		AssignmentReason = Text(reason, 500);
		MentorRevision++;
		Revision++;
	}

	public void Close()
	{
		if (Closed) throw new BusinessException(TeacherPilotErrors.Conflict);
		Closed = true;
		Revision++;
	}

	public void RecordActivity() => Revision++;
}
