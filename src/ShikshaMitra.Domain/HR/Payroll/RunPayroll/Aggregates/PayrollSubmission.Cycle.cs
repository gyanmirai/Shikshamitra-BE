using System;
using System.Text.Json;
using Volo.Abp;
using Volo.Abp.Data;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

public partial class PayrollSubmission
{
	public const string Waiting = "Waiting";

	public Guid? FinalReviewerId => this.GetProperty<Guid?>(nameof(FinalReviewerId));
	public void SetFinalReviewer(Guid userId) => this.SetProperty(nameof(FinalReviewerId), userId);

	public Guid? CycleId => this.GetProperty<Guid?>(nameof(CycleId));
	public Guid[] ReturnedEmployeeIds => this.GetProperty<string>(nameof(ReturnedEmployeeIds)) is { } json
		? JsonSerializer.Deserialize<Guid[]>(json)! : [];

	public void RecordReturn(Guid[] employees) => this.SetProperty(nameof(ReturnedEmployeeIds), JsonSerializer.Serialize(employees));

	public void JoinCycle(Guid cycleId)
	{
		if (State != Pending || CycleId.HasValue || SelfFinalization || cycleId == Guid.Empty)
			throw new BusinessException("PAYROLL_WORKFLOW_TRANSITION_INVALID");
		this.SetProperty(nameof(CycleId), cycleId);
		if (!StageId.HasValue) State = Waiting;
	}

	public void UpdateReviewProgress(Guid[] outstanding, bool waiting, Guid? actor = null, string? reason = null)
	{
		if (StageId.HasValue || !CycleId.HasValue || State is not (Waiting or Pending))
			throw new BusinessException("PAYROLL_WORKFLOW_TRANSITION_INVALID");
		this.SetProperty(nameof(ReturnedEmployeeIds), JsonSerializer.Serialize(outstanding));
		State = waiting || outstanding.Length != 0 ? Waiting : Pending;
		if (reason != null)
		{
			ReasonCode = "return";
			ResolutionReason = reason;
			ResolvedByUserId = actor;
		}
		Version++;
	}

	public void CloseWaiting(string state, DateTime now, Guid actor, string reason)
	{
		if (State != Waiting || state is not (Returned or Withdrawn))
			throw new BusinessException("PAYROLL_WORKFLOW_TRANSITION_INVALID");
		State = Pending;
		Resolve(Version, state, now, state == Returned ? "resubmitted" : "withdraw", actor, reason);
	}
}
