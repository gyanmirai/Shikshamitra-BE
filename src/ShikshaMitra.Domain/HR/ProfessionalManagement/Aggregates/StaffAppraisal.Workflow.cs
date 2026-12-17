using System;
using System.Linq;
using System.Text.Json;
using Volo.Abp;

namespace ShikshaMitra.HR.ProfessionalManagement;

public record AppraisalInvitation(Guid EmployeeId, Guid UserId, string Relationship)
{
	public static string Key(Guid? employeeId, Guid userId) => $"{employeeId:N}:{userId:N}";
}

public record AppraisalWorkflow
{
	public AppraisalInvitation[] Invitations { get; init; } = [];
	public AppraisalContribution[] Contributions { get; init; } = [];
	public AppraisalApproval[] Approvals { get; init; } = [];
	public AppraisalImprovementPlan? ImprovementPlan { get; init; }
	public AppraisalFollowUp[] FollowUps { get; init; } = [];
}

public partial class StaffAppraisal
{
	public int ApprovalLevels { get; private set; } = 1;
	public Guid[] ApproverUserIds { get; private set; } = [];
	public Guid[] ContributorUserIds { get; private set; } = [];
	// Match both the assigned employee and their original account, including in paged inbox queries.
	public string[] PendingContributorKeys { get; private set; } = [];
	public DateOnly? NextFollowUp { get; private set; }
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

	public void Contribute(Guid userId, Guid? employeeId, int revision, string strengths, string suggestions)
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
		RecordAction("Contributed", userId);
	}

	private void RequireIndependent(Guid userId)
	{
		if (userId == EmployeeUserId || userId == ReviewerUserId || userId == PublisherUserId ||
			ContributorUserIds.Contains(userId) || ApproverUserIds.Contains(userId))
			throw new BusinessException(AppraisalErrors.InvalidInput);
	}

	public void Approve(Guid userId, int revision, string note)
	{
		Expect(revision, AppraisalStatus.AwaitingApproval);
		RequireIndependent(userId);
		var workflow = Workflow();
		var approval = new AppraisalApproval(Required(note), DateTimeOffset.UtcNow);
		WorkflowJson = JsonSerializer.Serialize(workflow with { Approvals = [.. workflow.Approvals, approval] });
		ApproverUserIds = [.. ApproverUserIds, userId];
		if (ApproverUserIds.Length == ApprovalLevels - 1)
			Status = AppraisalStatus.AwaitingPublication;
		RecordAction("Approved", userId);
	}

	private void SetImprovementPlan(AppraisalCycle cycle, AppraisalImprovementPlan plan)
	{
		if (plan.DueDate < cycle.StartsOn) throw new BusinessException(AppraisalErrors.InvalidInput);
		var validated = new AppraisalImprovementPlan(Required(plan.Objective), Required(plan.SuccessMeasure),
			Required(plan.Support), plan.DueDate);
		WorkflowJson = JsonSerializer.Serialize(Workflow() with { ImprovementPlan = validated });
		NextFollowUp = validated.DueDate;
	}

	public void FollowUp(Guid userId, int revision, string note, bool completed, DateOnly? nextDate)
	{
		if (Revision != revision || NextFollowUp == null ||
			Status is not (AppraisalStatus.Published or AppraisalStatus.Acknowledged or AppraisalStatus.Resolved))
			throw new BusinessException(AppraisalErrors.Conflict);
		var now = DateTimeOffset.UtcNow;
		var today = DateOnly.FromDateTime(now.ToOffset(TimeSpan.FromMinutes(330)).DateTime);
		if (completed == nextDate.HasValue || nextDate <= today)
			throw new BusinessException(AppraisalErrors.InvalidInput);
		var workflow = Workflow();
		var update = new AppraisalFollowUp(Required(note), completed, nextDate, now);
		WorkflowJson = JsonSerializer.Serialize(workflow with { FollowUps = [.. workflow.FollowUps, update] });
		NextFollowUp = nextDate;
		RecordAction(completed ? "PlanCompleted" : "FollowedUp", userId);
	}

	private void RecordAction(string action, Guid userId)
	{
		Revision++;
		HistoryJson = JsonSerializer.Serialize(History().Append(new AppraisalEvent(action, userId, DateTimeOffset.UtcNow)));
	}
}
