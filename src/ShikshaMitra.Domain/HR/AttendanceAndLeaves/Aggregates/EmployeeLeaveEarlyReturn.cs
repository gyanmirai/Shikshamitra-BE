using System;
using Volo.Abp;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

/// <summary>
/// Records why approved leave ended early. Days in a locked payroll month stay on the leave
/// and are returned to the balance only after a second person approves the credit.
/// </summary>
public class EmployeeLeaveEarlyReturn : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
	public const int MaxReasonLength = 500;

	public Guid? TenantId { get; private set; }
	public Guid EmployeeLeaveId { get; private set; }
	public Guid EmployeeId { get; private set; }
	public DateOnly PreviousEndDate { get; private set; }
	public DateOnly ReturnDate { get; private set; }
	public string Reason { get; private set; } = null!;
	public decimal RestoredUnits { get; private set; }
	public decimal CreditUnits { get; private set; }
	public LeaveCreditStatus CreditStatus { get; private set; }
	/// <summary>An exit ended the leave, so correcting the exit also reverses the credit.</summary>
	public bool RecordedByExit { get; private set; }
	public Guid RecordedBy { get; private set; }
	public Guid? DecidedBy { get; private set; }
	public DateTime? DecidedAt { get; private set; }
	public string? DecisionRemarks { get; private set; }

	private EmployeeLeaveEarlyReturn() { }

	internal EmployeeLeaveEarlyReturn(
		Guid id, Guid? tenantId, EmployeeLeave leave, DateOnly returnDate, string reason,
		decimal restoredUnits, decimal creditUnits, Guid recordedBy, bool recordedByExit = false) : base(id)
	{
		TenantId = tenantId;
		EmployeeLeaveId = leave.Id;
		EmployeeId = leave.EmployeeId;
		PreviousEndDate = leave.EndDateOnly;
		ReturnDate = returnDate;
		Reason = Check.NotNullOrWhiteSpace(reason, nameof(reason), MaxReasonLength).Trim();
		RestoredUnits = restoredUnits;
		CreditUnits = creditUnits;
		CreditStatus = creditUnits > 0m ? LeaveCreditStatus.Pending : LeaveCreditStatus.NotRequired;
		RecordedBy = recordedBy;
		RecordedByExit = recordedByExit;
	}

	internal void ReverseCredit()
	{
		if (!RecordedByExit || CreditStatus is not (LeaveCreditStatus.Pending or LeaveCreditStatus.Approved))
			throw new BusinessException(HRErrorCodes.LeaveCreditNotPending);
		CreditStatus = LeaveCreditStatus.Reversed;
	}

	internal void DecideCredit(bool approve, Guid decidedBy, DateTime decidedAt, string? remarks)
	{
		if (CreditStatus != LeaveCreditStatus.Pending)
			throw new BusinessException(HRErrorCodes.LeaveCreditNotPending);
		if (approve && decidedBy == RecordedBy)
			throw new BusinessException(HRErrorCodes.LeaveCreditSecondPersonRequired);

		CreditStatus = approve ? LeaveCreditStatus.Approved : LeaveCreditStatus.Declined;
		DecidedBy = decidedBy;
		DecidedAt = decidedAt;
		DecisionRemarks = string.IsNullOrWhiteSpace(remarks) ? null : Check.Length(remarks.Trim(), nameof(remarks), MaxReasonLength);
	}
}
