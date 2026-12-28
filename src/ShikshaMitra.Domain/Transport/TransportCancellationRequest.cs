using System;
using Volo.Abp;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Transport;

public class TransportCancellationRequest : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
	public Guid? TenantId { get; private set; }
	public Guid AcademicYearId { get; private set; }
	public Guid AcademicMediumId { get; private set; }
	public Guid StudentId { get; private set; }
	public Guid MemberId { get; private set; }
	public Guid AssignmentId { get; private set; }
	public Guid RequesterId { get; private set; }
	public string StudentName { get; private set; } = string.Empty;
	public DateOnly RequestedLastServiceDate { get; private set; }
	public string Reason { get; private set; } = string.Empty;
	public TransportApplicationStatus Status { get; private set; }
	public Guid? ReviewedById { get; private set; }
	public DateTime? ReviewedAt { get; private set; }
	public string? Remarks { get; private set; }
	public DateOnly? EffectiveLastServiceDate { get; private set; }
	public string FinanceStatus { get; private set; } = "NeedsReview";
	public decimal? FinanceOutstanding { get; private set; }
	public decimal? FinanceCancelledAmount { get; private set; }
	public decimal? FinancePrepaidCredit { get; private set; }

	private TransportCancellationRequest() { }

	public TransportCancellationRequest(Guid id, Guid tenantId, Guid academicYearId, Guid academicMediumId,
		Guid studentId, Guid memberId, Guid assignmentId, string studentName, Guid requesterId,
		DateOnly requestedLastServiceDate, string reason) : base(id)
	{
		TenantId = Check.NotDefaultOrNull<Guid>(tenantId, nameof(tenantId));
		AcademicYearId = Check.NotDefaultOrNull<Guid>(academicYearId, nameof(academicYearId));
		AcademicMediumId = Check.NotDefaultOrNull<Guid>(academicMediumId, nameof(academicMediumId));
		StudentId = Check.NotDefaultOrNull<Guid>(studentId, nameof(studentId));
		MemberId = Check.NotDefaultOrNull<Guid>(memberId, nameof(memberId));
		AssignmentId = Check.NotDefaultOrNull<Guid>(assignmentId, nameof(assignmentId));
		RequesterId = Check.NotDefaultOrNull<Guid>(requesterId, nameof(requesterId));
		StudentName = Check.NotNullOrWhiteSpace(studentName, nameof(studentName), 150).Trim();
		Reason = Check.NotNullOrWhiteSpace(reason, nameof(reason), 500).Trim();
		RequestedLastServiceDate = requestedLastServiceDate;
		Status = TransportApplicationStatus.Pending;
	}

	public bool IsOpen => Status is TransportApplicationStatus.Pending or TransportApplicationStatus.Hold;

	public void Decide(TransportApplicationStatus status, Guid reviewerId, DateTime reviewedAt, string? remarks)
	{
		if (!IsOpen || status is not (TransportApplicationStatus.Pending or TransportApplicationStatus.Hold or TransportApplicationStatus.Rejected))
			throw new BusinessException(TransportErrorCodes.ApplicationInvalidStatus);
		if (status == TransportApplicationStatus.Hold && string.IsNullOrWhiteSpace(remarks))
			throw new BusinessException(TransportErrorCodes.ApplicationHoldReasonRequired);
		RecordReview(status, reviewerId, reviewedAt, remarks);
	}

	public void Approve(DateOnly lastServiceDate, Guid reviewerId, DateTime reviewedAt, string? remarks,
		string financeStatus, decimal? outstanding, decimal? cancelled, decimal? prepaidCredit)
	{
		if (!IsOpen) throw new BusinessException(TransportErrorCodes.ApplicationInvalidStatus);
		RecordReview(TransportApplicationStatus.Approved, reviewerId, reviewedAt, remarks);
		EffectiveLastServiceDate = lastServiceDate;
		FinanceStatus = Check.NotNullOrWhiteSpace(financeStatus, nameof(financeStatus), 40);
		FinanceOutstanding = outstanding;
		FinanceCancelledAmount = cancelled;
		FinancePrepaidCredit = prepaidCredit;
	}

	public void Withdraw()
	{
		if (!IsOpen) throw new BusinessException(TransportErrorCodes.ApplicationInvalidStatus);
		Status = TransportApplicationStatus.Cancelled;
	}

	private void RecordReview(TransportApplicationStatus status, Guid reviewerId, DateTime reviewedAt, string? remarks)
	{
		Status = status;
		ReviewedById = Check.NotDefaultOrNull<Guid>(reviewerId, nameof(reviewerId));
		ReviewedAt = reviewedAt;
		Remarks = string.IsNullOrWhiteSpace(remarks) ? null : Check.Length(remarks.Trim(), nameof(remarks), 500);
	}
}
