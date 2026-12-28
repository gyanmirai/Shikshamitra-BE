using System;
using System.Linq;
using System.Text.Json;
using Volo.Abp;

namespace ShikshaMitra.HR.ProfessionalManagement;

public partial class StaffAppraisal
{
	public int ApprovalLevels { get; private set; } = 1;
	public Guid[] ApproverUserIds { get; private set; } = [];
	public Guid[] ContributorUserIds { get; private set; } = [];
	public string[] PendingContributorKeys { get; private set; } = [];
	public DateOnly? NextFollowUp { get; private set; }
	public bool HasImprovementPlan { get; private set; }
	public string WorkflowJson { get; private set; } = "{}";

	public AppraisalWorkflow Workflow() => JsonSerializer.Deserialize<AppraisalWorkflow>(WorkflowJson)!;

	private void ConfigureWorkflow(int levels, AppraisalInvitation[] invitations)
	{
		if (levels is < 1 or > 4 || invitations.Length > 8 || invitations.Any(i =>
			i.EmployeeId == Guid.Empty || i.EmployeeId == EmployeeId || i.EmployeeId == ReviewerId ||
			i.UserId == Guid.Empty || i.UserId == EmployeeUserId || i.UserId == ReviewerUserId ||
			i.Relationship is not ("Peer" or "DirectReport" or "Supervisor" or "Colleague")) ||
			invitations.Select(i => i.UserId).Distinct().Count() != invitations.Length ||
			invitations.Select(i => i.EmployeeId).Distinct().Count() != invitations.Length)
			throw new BusinessException(AppraisalErrors.InvalidInput);
		ApprovalLevels = levels;
		if (invitations.Length == 0) return;
		ContributorUserIds = invitations.Select(i => i.UserId).ToArray();
		PendingContributorKeys = invitations.Select(i => AppraisalInvitation.Key(i.EmployeeId, i.UserId)).ToArray();
		WorkflowJson = JsonSerializer.Serialize(new AppraisalWorkflow { Invitations = invitations });
	}

	public void Contribute(DateTimeOffset now, Guid userId, Guid? employeeId, int revision, string strengths, string suggestions)
	{
		var key = AppraisalInvitation.Key(employeeId, userId);
		if (revision != Revision || Status is not (AppraisalStatus.AwaitingReflection or AppraisalStatus.AwaitingReview) ||
			!PendingContributorKeys.Contains(key))
			throw new BusinessException(AppraisalErrors.Conflict);
		var workflow = Workflow();
		var invitation = workflow.Invitations.Single(i => i.UserId == userId && i.EmployeeId == employeeId);
		var contribution = new AppraisalContribution(invitation.Relationship, Required(strengths), Required(suggestions));
		WorkflowJson = JsonSerializer.Serialize(workflow with { Contributions = [.. workflow.Contributions, contribution] });
		PendingContributorKeys = PendingContributorKeys.Where(x => x != key).ToArray();
		RecordAction(now, "Contributed", userId);
	}

	private void RequireIndependent(Guid userId)
	{
		if (userId == EmployeeUserId || userId == ReviewerUserId || userId == PublisherUserId ||
			ContributorUserIds.Contains(userId) || ApproverUserIds.Contains(userId))
			throw new BusinessException(AppraisalErrors.InvalidInput);
	}

	public void Approve(DateTimeOffset now, Guid userId, int revision, string note)
	{
		Expect(revision, AppraisalStatus.AwaitingApproval);
		RequireIndependent(userId);
		var workflow = Workflow();
		var approval = new AppraisalApproval(Required(note), now);
		WorkflowJson = JsonSerializer.Serialize(workflow with { Approvals = [.. workflow.Approvals, approval] });
		ApproverUserIds = [.. ApproverUserIds, userId];
		if (ApproverUserIds.Length == ApprovalLevels - 1)
			Status = AppraisalStatus.AwaitingPublication;
		RecordAction(now, "Approved", userId);
	}

	private void SetImprovementPlan(AppraisalCycle cycle, AppraisalImprovementPlan plan)
	{
		if (plan.DueDate < cycle.StartsOn) throw new BusinessException(AppraisalErrors.InvalidInput);
		var validated = new AppraisalImprovementPlan(Required(plan.Objective), Required(plan.SuccessMeasure),
			Required(plan.Support), plan.DueDate);
		WorkflowJson = JsonSerializer.Serialize(Workflow() with { ImprovementPlan = validated });
		HasImprovementPlan = true;
		NextFollowUp = validated.DueDate;
	}

	public void FollowUp(DateTimeOffset now, Guid userId, int revision, string note, bool completed, DateOnly? nextDate)
	{
		if (Revision != revision || NextFollowUp == null ||
			Status is not (AppraisalStatus.Published or AppraisalStatus.Acknowledged or AppraisalStatus.Resolved))
			throw new BusinessException(AppraisalErrors.Conflict);
		var today = DateOnly.FromDateTime(now.ToOffset(TimeSpan.FromMinutes(330)).DateTime);
		if (completed == nextDate.HasValue || nextDate <= today)
			throw new BusinessException(AppraisalErrors.InvalidInput);
		var workflow = Workflow();
		var update = new AppraisalFollowUp(Required(note), completed, nextDate, now);
		WorkflowJson = JsonSerializer.Serialize(workflow with { FollowUps = [.. workflow.FollowUps, update] });
		NextFollowUp = nextDate;
		RecordAction(now, completed ? "PlanCompleted" : "FollowedUp", userId);
	}

	private void RecordAction(DateTimeOffset now, string action, Guid userId)
	{
		Revision++;
		HistoryJson = JsonSerializer.Serialize(History().Append(new AppraisalEvent(action, userId, now)));
	}
}
