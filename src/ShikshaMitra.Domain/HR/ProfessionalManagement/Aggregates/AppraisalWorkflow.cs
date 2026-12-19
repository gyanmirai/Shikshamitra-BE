namespace ShikshaMitra.HR.ProfessionalManagement;

public record AppraisalWorkflow
{
	public AppraisalInvitation[] Invitations { get; init; } = [];
	public AppraisalContribution[] Contributions { get; init; } = [];
	public AppraisalApproval[] Approvals { get; init; } = [];
	public AppraisalImprovementPlan? ImprovementPlan { get; init; }
	public AppraisalFollowUp[] FollowUps { get; init; } = [];
}
