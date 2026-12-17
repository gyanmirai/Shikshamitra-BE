using System;
using Volo.Abp;
using Volo.Abp.Domain.Entities;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.HR.ProfessionalManagement;

public class TeacherPilotMember : TeacherPilotRecord
{
	public Guid CohortId { get; private set; }
	public Guid TeacherEmployeeId { get; private set; }
	public Guid? MentorEmployeeId { get; private set; }
	public int MentorRevision { get; private set; }
	public int CohortRevision { get; private set; }
	public string GoalPrompt { get; private set; } = "";
	public string GujaratiPrompt { get; private set; } = "";
	public bool Closed { get; private set; }
	public string AssignmentReason { get; private set; } = "";

	protected TeacherPilotMember() { }
	public TeacherPilotMember(Guid id, Guid tenantId, TeacherPilotCohort cohort, Guid teacher, Guid? mentor) : base(id, tenantId)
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
