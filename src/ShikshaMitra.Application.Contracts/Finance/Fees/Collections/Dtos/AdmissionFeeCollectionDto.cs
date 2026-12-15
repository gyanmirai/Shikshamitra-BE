using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using ShikshaMitra.Finance.Fees.StudentFeeAssignment.Dtos;

namespace ShikshaMitra.Finance.Fees.Collections.Dtos;

/// <summary>Finance-owned balance shared by an admission application and its onboarding case.</summary>
public class AdmissionFeeCollectionDto
{
	public Guid ApplicationId { get; set; }
	public Guid? AccountId { get; set; }
	public Guid? StudentId { get; set; }
	public string ApplicantName { get; set; } = string.Empty;
	public string ApplicationNumber { get; set; } = string.Empty;
	public AdmissionCollectionAcademicYearDto AcademicYear { get; set; } = new();
	public string Currency { get; set; } = string.Empty;
	public string StructureName { get; set; } = string.Empty;
	public int StructureRevision { get; set; }
	public decimal? TotalAmount { get; set; }
	public decimal? FullYearTotal { get; set; }
	public decimal? ScheduledFeeAmount { get; set; }
	public decimal ConcessionAmount { get; set; }
	public decimal AdjustmentCreditAmount { get; set; }
	/// <summary>Confirmed principal payments before refunds, excluding amounts awaiting verification.</summary>
	public decimal ConfirmedReceivedAmount { get; set; }
	/// <summary>Recorded principal refunds net of any reversals or returns.</summary>
	public decimal RefundedAmount { get; set; }
	/// <summary>Principal payments retained after confirmed refunds.</summary>
	public decimal ConfirmedPaidAmount { get; set; }
	public decimal PendingVerificationAmount { get; set; }
	public decimal? OutstandingAmount { get; set; }
	public bool CanCollect { get; set; }
	/// <summary>Prepared Finance ledger, charges and late fees are clear, with no payment awaiting verification.</summary>
	public bool IsSettled { get; set; }
	public string? Blocker { get; set; }
	public bool HasPaymentEvidence { get; set; }
	public FeeProrationResultDto? Proration { get; set; }
	public AdmissionProrationPolicyDto? ProrationPolicy { get; set; }
	public List<AdmissionCollectionFeeHeadDto> FeeHeads { get; set; } = [];
	public List<AdmissionCollectionReceiptDto> Receipts { get; set; } = [];
	public bool HasMoreReceipts { get; set; }
	public List<AssignmentHeadDto> VariableFeeHeads { get; set; } = [];
	public AdmissionFeeAssignmentEditorDto? AssignmentEditor { get; set; }
}

public class AdmissionFeeAssignmentEditorDto
{
	public AssignmentCandidateDto Structure { get; set; } = new();
	public List<AssignmentPolicyDto> PolicyOptions { get; set; } = [];
	public bool CanOverrideDates { get; set; }
	public bool CanOverridePolicies { get; set; }
	public bool IsPrepared { get; set; }
}

/// <summary>The immutable proration policy version used for this admission calculation.</summary>
public class AdmissionProrationPolicyDto
{
	public Guid? PolicyId { get; set; }
	public Guid? PolicyVersionId { get; set; }
	public string PolicyName { get; set; } = string.Empty;
	public int PolicyVersion { get; set; }
	public string Source { get; set; } = string.Empty;
}

public class AdmissionCollectionAcademicYearDto
{
	public Guid Id { get; set; }
	public string Name { get; set; } = string.Empty;
	public int Year { get; set; }
	public DateTime StartDate { get; set; }
	public DateTime EndDate { get; set; }
}

public class AdmissionCollectionFeeHeadDto
{
	public Guid FeeHeadId { get; set; }
	public string FeeHeadName { get; set; } = string.Empty;
	public decimal TotalAmount { get; set; }
	public decimal PaidAmount { get; set; }
	public decimal RefundedAmount { get; set; }
	public decimal OutstandingAmount { get; set; }
	public string Status { get; set; } = "pending";
}

public class AdmissionCollectionReceiptDto
{
	public string Scope { get; set; } = "fee";
	public Guid Id { get; set; }
	public string ReceiptNumber { get; set; } = string.Empty;
	public decimal Amount { get; set; }
	public string Status { get; set; } = "confirmed";
	public DateTimeOffset CollectedAt { get; set; }
	public List<string> PaymentMethods { get; set; } = [];
}

public class AdmissionFeeAssignmentInput
{
	/// <summary>Only Finance-configured variable heads may receive initial amounts.</summary>
	public List<VariableFeeHeadAmountDto> VariableFeeHeads { get; set; } = [];
	public Guid? ProrationPolicyVersionId { get; set; }
	public Guid? ExpectedStructureId { get; set; }
	public List<Guid>? ExpectedOptionalHeadIds { get; set; }
	public List<AssignmentServicePeriodDto> ServicePeriods { get; set; } = [];
	public List<AssignmentPolicySelectionDto> Policies { get; set; } = [];
	[MaxLength(500)]
	public string? AssignmentPolicyOverrideReason { get; set; }
}

public class PrepareAdmissionFeeCollectionDto : AdmissionFeeAssignmentInput
{
	[MaxLength(500)]
	public string? PolicyOverrideReason { get; set; }
}

/// <summary>No student or academic-scope identifier is accepted from the client.</summary>
public class CollectAdmissionFeeInput
{
	public AutomaticCollectionSelectionDto? AutomaticAllocation { get; set; }
	[Required, MaxLength(100)]
	public string IdempotencyKey { get; set; } = string.Empty;
	[MaxLength(1000)]
	public string? Notes { get; set; }
	public bool? PaymentConfirmed { get; set; }
	public List<AdmissionDueFeePaymentDto> DueFeePayments { get; set; } = [];
	public List<AdmissionChargePaymentDto> ChargePayments { get; set; } = [];
	public List<AdmissionLateFeePaymentDto> LateFeePayments { get; set; } = [];
	[Required, MinLength(1), MaxLength(5)]
	public List<AdmissionFeePaymentDto> Payments { get; set; } = [];
}

public class AdmissionDueFeePaymentDto
{
	public Guid DueFeeId { get; set; }
	public Guid FeeHeadId { get; set; }
	public decimal Amount { get; set; }
}

public class AdmissionChargePaymentDto
{
	public Guid ChargeId { get; set; }
	public decimal Amount { get; set; }
}

public class AdmissionLateFeePaymentDto
{
	public Guid DueFeeId { get; set; }
	public decimal Amount { get; set; }
}

public class AdmissionFeePaymentDto
{
	public Guid? BankAccountId { get; set; }
	public PaymentMethodEnum PaymentMethod { get; set; }
	public decimal Amount { get; set; }
	public Dictionary<string, object?>? Details { get; set; }
}
