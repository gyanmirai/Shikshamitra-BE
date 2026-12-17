using System;
using Volo.Abp;

namespace ShikshaMitra.HR.ProfessionalManagement;

public class TeacherGrowthPlan : TeacherPilotRecord
{
	public Guid MemberId { get; private set; }
	public TeacherGoalStatus Status { get; private set; }
	public string Goal { get; private set; } = "";
	public string Action { get; private set; } = "";
	public string Support { get; private set; } = "";
	public DateOnly DueOn { get; private set; }
	public string ObservationContext { get; private set; } = "";
	public string Strength { get; private set; } = "";
	public string NextAction { get; private set; } = "";
	public DateOnly? FollowUpDueOn { get; private set; }
	public int ObservationMentorRevision { get; private set; }
	public bool ObservationShared { get; private set; }
	public string TeacherContext { get; private set; } = "";
	public string Handover { get; private set; } = "";
	public int HandoverMentorRevision { get; private set; }
	public DateOnly? FollowedUpOn { get; private set; }
	public string FollowUp { get; private set; } = "";
	public int FollowUpMentorRevision { get; private set; }
	public string ClosureReason { get; private set; } = "";

	protected TeacherGrowthPlan() { }
	public TeacherGrowthPlan(Guid id, Guid tenantId, Guid memberId) : base(id, tenantId) => MemberId = memberId;

	public void Propose(string? goal, string? action, string? support, DateOnly dueOn)
	{
		Require(Status == TeacherGoalStatus.Proposed);
		Goal = Text(goal, 2000);
		Action = Text(action, 2000);
		Support = Text(support, 2000, false);
		DueOn = dueOn;
		Revision++;
	}

	public void Agree()
	{
		Require(Status == TeacherGoalStatus.Proposed && Revision > 0);
		Status = TeacherGoalStatus.Agreed;
		Revision++;
	}

	public void DraftObservation(int mentorRevision, string? context, string? strength, string? action, DateOnly followUpDueOn)
	{
		Require(Status == TeacherGoalStatus.Agreed && !ObservationShared);
		ObservationContext = Text(context, 2000);
		Strength = Text(strength, 2000);
		NextAction = Text(action, 2000);
		FollowUpDueOn = followUpDueOn;
		ObservationMentorRevision = mentorRevision;
		Revision++;
	}

	public void ShareObservation(int mentorRevision)
	{
		Require(Status == TeacherGoalStatus.Agreed && !ObservationShared &&
			ObservationMentorRevision == mentorRevision && FollowUpDueOn.HasValue);
		ObservationShared = true;
		Revision++;
	}

	public void RecordTeacherContext(string? context)
	{
		Require(Status == TeacherGoalStatus.Agreed && ObservationShared);
		TeacherContext = Text(context, 2000);
		Revision++;
	}

	public void ShareHandover(int mentorRevision, string? summary)
	{
		Require(Status == TeacherGoalStatus.Agreed && ObservationShared && ObservationMentorRevision != mentorRevision);
		Handover = Text(summary, 2000);
		HandoverMentorRevision = mentorRevision;
		Revision++;
	}

	public void RecordFollowUp(int mentorRevision, DateOnly date, string? outcome, bool selfDirected = false)
	{
		Require(Status == TeacherGoalStatus.Agreed && (ObservationShared || selfDirected) && FollowedUpOn is null);
		FollowedUpOn = date;
		FollowUp = Text(outcome, 2000);
		FollowUpMentorRevision = mentorRevision;
		Revision++;
	}

	public void Close(bool defer, string? reason)
	{
		Require(Status == TeacherGoalStatus.Agreed && (defer || FollowedUpOn.HasValue));
		ClosureReason = Text(reason, 2000, defer);
		Status = defer ? TeacherGoalStatus.Deferred : TeacherGoalStatus.Completed;
		Revision++;
	}

	public void ForgetUnsharedObservation()
	{
		if (ObservationShared || FollowUpDueOn is null) return;
		ObservationContext = Strength = NextAction = "";
		FollowUpDueOn = null;
		ObservationMentorRevision = 0;
		Revision++;
	}

	private static void Require(bool allowed)
	{
		if (!allowed) throw new BusinessException(TeacherPilotErrors.Conflict);
	}
}
