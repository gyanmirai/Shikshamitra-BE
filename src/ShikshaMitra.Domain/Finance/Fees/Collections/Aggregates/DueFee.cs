using ShikshaMitra.Finance.Fees.Collections;
using ShikshaMitra.Finance.Fees.Concessions;
using ShikshaMitra.Finance.Fees.FeeAdjustment;
using ShikshaMitra.Finance.Fees.Settings.PaymentTerms;
using ShikshaMitra.Domain.Finance.Policies;
using ShikshaMitra.Finance.Fees.StudentFeeAssignment;
using System;
using Volo.Abp;
using Volo.Abp.Data;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Finance.Fees.FeeCollection;

/// <summary>
/// A single fee obligation for a student — either a legacy monthly slice or a
/// Payment Term installment snapshot. Monetary mutations go through ApplyPayment/ApplyRefund.
/// </summary>
public class DueFee : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
	public Guid? TenantId { get; private set; }
	public Guid? StudentId { get; private set; }
	public Guid? FinanceFeeAccountId { get; private set; }
	public void LinkStudent(Guid studentId) => StudentId = FinanceFeePayerIdentity.LinkStudent(StudentId, studentId);
	public void BindFinanceFeeAccount(Guid accountId) => FinanceFeeAccountId =
		FinanceFeePayerIdentity.BindAccount(FinanceFeeAccountId, accountId);
    public decimal? AllocationPercentage { get; private set; }
	public void PreserveAllocation(decimal percentage)
	{
		if (percentage < 0 || percentage > 100 || AllocationPercentage.HasValue) throw new ArgumentOutOfRangeException(nameof(percentage));
		AllocationPercentage = percentage;
	}
	public Guid? StudentFeeStructureId { get; private set; }
    public void BindAssignment(Guid assignmentId)
    {
        if (StudentFeeStructureId == assignmentId && assignmentId != Guid.Empty) return;
        if (assignmentId == Guid.Empty || StudentFeeStructureId.HasValue)
            throw new ArgumentException("A due can be bound to an assignment only once.");
        StudentFeeStructureId = assignmentId;
    }
	public Guid FeeHeadId { get; private set; }
	public MonthEnum Month { get; private set; }
	public int Year { get; private set; }
	public bool IsOneTime { get; private set; }

	/// <summary>
	/// The date this obligation becomes overdue — feeds LateFeeCalculationService's daysLate
	/// input (Finance/Policies). No per-school "due day of month" setting exists yet, so this
	/// is computed by the caller (DueFeeManager) using DueFeeManager.DefaultDueDayOfMonth; a
	/// real per-school configuration is a documented follow-up, not silently assumed elsewhere.
	/// </summary>
	public DateTime? DueDate { get; private set; }
	public decimal OriginalAmount { get; private set; }
	/// <summary>Installment amount before proration.</summary>
	public decimal ScheduledAmount { get; private set; }
	public decimal NetAmount { get; private set; }
	public decimal PaidAmount { get; private set; }
	public decimal OutstandingAmount { get; private set; }

	// Stored in the aggregate's existing JSON extension column; independent of principal.
	public decimal GetAssessedLateFeeAmount() => this.GetProperty<decimal>("AssessedLateFeeAmount", 0m);
	public string? GetLateFeeAssessmentExplanation() => this.GetProperty<string>("LateFeeAssessmentExplanation", string.Empty);
	public string? GetLateFeeAssessmentPeriodJson() => this.GetProperty<string>("LateFeeAssessmentPeriodJson", null);
	public DateTimeOffset? GetLateFeeAssessedAt()
	{
		// JSON extra properties can materialize a saved timestamp as DateTime.
		// Legacy values without a kind represent UTC, independent of the host timezone.
		if (this.GetProperty("LateFeeAssessedAt") is DateTime timestamp)
			return new DateTimeOffset(timestamp.Kind == DateTimeKind.Unspecified
				? DateTime.SpecifyKind(timestamp, DateTimeKind.Utc) : timestamp);
		return this.GetProperty<DateTimeOffset?>("LateFeeAssessedAt");
	}
	public Guid? GetLateFeeAssessmentPolicyVersionId() => this.GetProperty<Guid?>("LateFeeAssessmentPolicyVersionId");

	public void PreserveLateFeeAssessment(decimal amount, DateTimeOffset assessedAt, Guid policyVersionId, string explanation,
		string? appliedPeriodJson)
	{
		if (amount < 0m) throw new ArgumentOutOfRangeException(nameof(amount));
		if (policyVersionId == Guid.Empty) throw new ArgumentException("The collection policy version is required.", nameof(policyVersionId));
		if (amount <= GetAssessedLateFeeAmount()) return;
		this.SetProperty("AssessedLateFeeAmount", amount);
		this.SetProperty("LateFeeAssessedAt", assessedAt);
		this.SetProperty("LateFeeAssessmentPolicyVersionId", policyVersionId);
		this.SetProperty("LateFeeAssessmentExplanation", explanation);
		if (appliedPeriodJson != null) this.SetProperty("LateFeeAssessmentPeriodJson", appliedPeriodJson);
		else ExtraProperties.Remove("LateFeeAssessmentPeriodJson");
	}

	public void PreserveLateFeeAssessment(decimal amount, DateTimeOffset assessedAt, Guid policyVersionId, string explanation) =>
		PreserveLateFeeAssessment(amount, assessedAt, policyVersionId, explanation, null);

	/// <summary>Total amount already refunded against this obligation line.</summary>
	public decimal RefundedAmount { get; private set; }

	/// <summary>Total concession credit applied to this obligation line.</summary>
	public decimal ConcessionAmount { get; private set; }

	/// <summary>Total adjustment credit applied to this obligation line (reduces outstanding).</summary>
	public decimal AdjustmentCreditAmount { get; private set; }

	/// <summary>Permanent evidence survives payment/concession reversals.</summary>
	public bool HasPaymentEvidence() => PaidAmount > 0 || RefundedAmount > 0 || this.GetProperty<bool>("HasPaymentEvidence");
	public bool HasProtectedAssignmentUse() => this.GetProperty<bool>("HasProtectedAssignmentUse") ||
		NetAmount != 0 || ConcessionAmount != 0 || AdjustmentCreditAmount != 0 ||
		ReservedPaidCreditAmount != 0 || TransferredPaidCreditAmount != 0 ||
		GetAssessedLateFeeAmount() != 0 || GetWithdrawalProrationSource().HasValue;
	public void RecordPaymentEvidence() => this.SetProperty("HasPaymentEvidence", true);

	/// <summary>Archives an unused schedule through a checked UPDATE, never ABP's reloading delete path.</summary>
	public void SupersedeUnusedAssignment(Guid assignmentId)
	{
		if (assignmentId == Guid.Empty || StudentFeeStructureId != assignmentId || HasPaymentEvidence() || HasProtectedAssignmentUse())
			throw new BusinessException(AssignmentErrorCodes.StructureEditBlocked);
		IsDeleted = true;
	}

	public FeeStatus Status { get; private set; }

	// ── Payment Term schedule snapshot ────────────────────────────────────────

	public Guid? FeeStructureDetailId { get; private set; }
	public Guid? PaymentTermId { get; private set; }
	public Guid? PaymentTermVersionId { get; private set; }
	public Guid? PaymentTermInstallmentId { get; private set; }
	public int? InstallmentSequence { get; private set; }
	public string? InstallmentName { get; private set; }
	public DateTime? CoverageStartDate { get; private set; }
	public DateTime? CoverageEndDate { get; private set; }
	public DateTime? DemandDate { get; private set; }
	public DateTime? ScheduleDueDate { get; private set; }
	public ScheduleSource ScheduleSource { get; private set; }

	// ── Proration calculation snapshot ────────────────────────────────────────
	public Guid? ProrationPolicyId { get; private set; }
	public Guid? ProrationPolicyVersionId { get; private set; }
	public DateTime? ProrationChargeStartDate { get; private set; }
	public DateTime? ProrationChargeEndDate { get; private set; }
	public DateTime? ProrationEligibleStartDate { get; private set; }
	public DateTime? ProrationEligibleEndDate { get; private set; }
	public int? ProrationCoverageDays { get; private set; }
	public int? ProrationEligibleDays { get; private set; }
	public int? ProrationChargedDays { get; private set; }
	public decimal? ProrationFactor { get; private set; }
	public ProrationRuleType? ProrationRuleType { get; private set; }
	public ProrationRoundingMode? ProrationRoundingMode { get; private set; }
	public string? ProrationExplanation { get; private set; }

	/// <summary>
	/// Stable uniqueness key for idempotent generation.
	/// Legacy: <c>{feeHeadId}:{year}:{month}</c>
	/// PaymentTerm: <c>{feeStructureDetailId}:{versionId}:{sequence}</c>
	/// </summary>
	public string ScheduleInstanceKey { get; private set; } = string.Empty;

	private DueFee() { /* For ORM */ }

public DueFee(
		Guid id,
		Guid? tenantId,
		Guid? studentId,
		Guid feeHeadId,
		MonthEnum month,
		int year,
		bool isOneTime,
		decimal amount,
		DateTime? dueDate,
		Guid? feeStructureDetailId = null,
		Guid? paymentTermId = null,
		Guid? paymentTermVersionId = null,
		Guid? paymentTermInstallmentId = null,
		int? installmentSequence = null,
		string? installmentName = null,
		DateTime? coverageStartDate = null,
		DateTime? coverageEndDate = null,
		DateTime? demandDate = null,
		DateTime? scheduleDueDate = null,
		ScheduleSource scheduleSource = ScheduleSource.Legacy,
		decimal? scheduledAmount = null,
		Guid? prorationPolicyId = null,
		Guid? prorationPolicyVersionId = null,
		DateTime? prorationChargeStartDate = null,
		DateTime? prorationChargeEndDate = null,
		DateTime? prorationEligibleStartDate = null,
		DateTime? prorationEligibleEndDate = null,
		int? prorationCoverageDays = null,
		int? prorationEligibleDays = null,
		int? prorationChargedDays = null,
		decimal? prorationFactor = null,
		ProrationRuleType? prorationRuleType = null,
		ProrationRoundingMode? prorationRoundingMode = null,
		string? prorationExplanation = null,
		Guid? financeFeeAccountId = null)
		: base(id)
	{
		TenantId = tenantId;
		FinanceFeePayerIdentity.Validate(studentId, financeFeeAccountId);
		StudentId = studentId;
		FinanceFeeAccountId = financeFeeAccountId;
		FeeHeadId = feeHeadId;
		Month = month;
		Year = year;
		IsOneTime = isOneTime;
		DueDate = dueDate;
		OriginalAmount = amount;
		ScheduledAmount = scheduledAmount ?? amount;
		NetAmount = 0m;
		PaidAmount = 0m;
		OutstandingAmount = amount;
		RefundedAmount = 0m;
		ConcessionAmount = 0m;
		AdjustmentCreditAmount = 0m;
		Status = FeeStatus.Pending;

		FeeStructureDetailId = feeStructureDetailId;
		PaymentTermId = paymentTermId;
		PaymentTermVersionId = paymentTermVersionId;
		PaymentTermInstallmentId = paymentTermInstallmentId;
		InstallmentSequence = installmentSequence;
		InstallmentName = string.IsNullOrWhiteSpace(installmentName) ? null : installmentName.Trim();
		CoverageStartDate = coverageStartDate?.Date;
		CoverageEndDate = coverageEndDate?.Date;
		DemandDate = demandDate?.Date;
		ScheduleDueDate = scheduleDueDate?.Date;
		ScheduleSource = scheduleSource;
		if (prorationPolicyId.HasValue != prorationPolicyVersionId.HasValue)
			throw new ArgumentException("Proration policy and version must both be present or absent.");
		ProrationPolicyId = prorationPolicyId;
		ProrationPolicyVersionId = prorationPolicyVersionId;
		ProrationChargeStartDate = prorationChargeStartDate?.Date;
		ProrationChargeEndDate = prorationChargeEndDate?.Date;
		ProrationEligibleStartDate = prorationEligibleStartDate?.Date;
		ProrationEligibleEndDate = prorationEligibleEndDate?.Date;
		ProrationCoverageDays = prorationCoverageDays;
		ProrationEligibleDays = prorationEligibleDays;
		ProrationChargedDays = prorationChargedDays;
		ProrationFactor = prorationFactor;
		ProrationRuleType = prorationRuleType;
		ProrationRoundingMode = prorationRoundingMode;
		ProrationExplanation = string.IsNullOrWhiteSpace(prorationExplanation) ? null : prorationExplanation.Trim();
		ScheduleInstanceKey = BuildScheduleInstanceKey(
			scheduleSource,
			feeHeadId,
			year,
			month,
			feeStructureDetailId,
			paymentTermVersionId,
			installmentSequence);
	}

	public string GetDisplayInstallmentLabel()
	{
		if (!string.IsNullOrWhiteSpace(InstallmentName))
		{
			return InstallmentName!;
		}

		return $"{Month} {Year}";
	}

	/// <summary>
	/// A Payment Term row is created as an immutable schedule snapshot when the
	/// structure is assigned, but it becomes a generated bill only on its demand
	/// date. A scheduled row may still accept an explicitly allocated advance payment.
	/// Legacy rows remain generated immediately.
	/// </summary>
	public bool IsBillGeneratedOn(DateTime date) =>
		ScheduleSource == ScheduleSource.Legacy || !DemandDate.HasValue || DemandDate.Value.Date <= date.Date;

	public static string BuildScheduleInstanceKey(
		ScheduleSource scheduleSource,
		Guid feeHeadId,
		int year,
		MonthEnum month,
		Guid? feeStructureDetailId,
		Guid? paymentTermVersionId,
		int? installmentSequence)
	{
		if (scheduleSource == ScheduleSource.PaymentTerm &&
			feeStructureDetailId.HasValue &&
			paymentTermVersionId.HasValue &&
			installmentSequence.HasValue)
		{
			return $"{feeStructureDetailId:N}:{paymentTermVersionId:N}:{installmentSequence.Value}";
		}

		return $"{feeHeadId:N}:{year}:{(int) month}";
	}

	public void ApplyPayment(decimal amount)
	{
		if (amount <= 0m)
			throw new BusinessException(DueFeeErrorCodes.PaymentAmountMustBePositive)
				.WithData("Amount", amount);

		PaidAmount += amount;
		RecordPaymentEvidence();
		RecalculateBalancesAndStatus();
	}

	public void ApplyRefund(decimal amount)
	{
		if (amount <= 0m)
			throw new BusinessException(DueFeeErrorCodes.RefundAmountMustBePositive)
				.WithData("Amount", amount);

		var available = RefundableBalance;
		if (amount > available)
			throw new BusinessException(DueFeeErrorCodes.RefundExceedsPaidAmount)
				.WithData("Requested", amount)
				.WithData("Available", available);

		RefundedAmount += amount;
		RecalculateBalancesAndStatus();
	}

	public void ReverseRefund(decimal amount)
	{
		if (amount <= 0m)
			throw new BusinessException(DueFeeErrorCodes.ReverseAmountMustBePositive)
				.WithData("Amount", amount);
		if (amount > RefundedAmount)
			throw new BusinessException(DueFeeErrorCodes.ReverseExceedsPaidAmount)
				.WithData("Requested", amount)
				.WithData("Available", RefundedAmount);

		RefundedAmount -= amount;
		RecalculateBalancesAndStatus();
	}

	/// <summary>Credit held for pending transfers, stored with the due for atomic balance checks.</summary>
	public decimal ReservedPaidCreditAmount => this.GetProperty<decimal>("ReservedPaidCreditAmount", 0m);
	/// <summary>Settled paid value already transferred to another obligation.</summary>
	public decimal TransferredPaidCreditAmount => this.GetProperty<decimal>("TransferredPaidCreditAmount", 0m);
	public decimal UnpaidTransferOutAmount => this.GetProperty<decimal>("UnpaidTransferOutAmount", 0m);
	public decimal UnpaidTransferInAmount => this.GetProperty<decimal>("UnpaidTransferInAmount", 0m);
	public decimal EffectiveObligationAmount => OriginalAmount + UnpaidTransferInAmount - UnpaidTransferOutAmount;
	public decimal RefundableBalance
	{
		get
		{
			var committed = ReservedPaidCreditAmount + TransferredPaidCreditAmount;
			var retained = Math.Max(0m, PaidAmount - RefundedAmount - committed);
			if (committed == 0m) return retained;
			// Returning principal cash would unback a reserved or completed transfer.
			var uncommittedExcess = Math.Max(0m,
				PaidAmount - RefundedAmount + NetAmount - EffectiveObligationAmount - committed);
			return Math.Min(retained, uncommittedExcess);
		}
	}

	/// <summary>Paid money above the remaining obligation after approved concessions and adjustments.</summary>
	public decimal OverpaymentAmount => ProjectOverpaymentAfterCredit(0m);

	public decimal ProjectOverpaymentAfterCredit(decimal credit) => Math.Max(0m,
		PaidAmount - RefundedAmount + NetAmount + credit - EffectiveObligationAmount - TransferredPaidCreditAmount);

	/// <summary>Principal remaining after non-cash concessions and adjustment credits.</summary>
	public decimal NetPayableAmount => Math.Max(0m, EffectiveObligationAmount - NetAmount);

	/// <summary>Retained payment applied to principal; excess money remains separately refundable.</summary>
	public decimal AppliedPaymentAmount => Math.Min(RefundableBalance, NetPayableAmount);

	/// <summary>Retained payment above the remaining obligation. This is a candidate
	/// source only; a transfer also needs an atomic reservation and consumption.</summary>
	public decimal AdjustableBalance => Math.Max(0m, OverpaymentAmount - ReservedPaidCreditAmount);

	public void TransferUnpaidOut(decimal amount)
	{
		if (amount <= 0m || decimal.Round(amount, 2) != amount || amount > OutstandingAmount)
			throw new BusinessException(FeeAdjustmentErrorCodes.SourceExceedsAdjustableBalance)
				.WithData("DueFeeId", Id).WithData("Requested", amount)
				.WithData("Available", OutstandingAmount);
		this.SetProperty("UnpaidTransferOutAmount", UnpaidTransferOutAmount + amount);
		this.SetProperty("HasProtectedAssignmentUse", true);
		RecalculateBalancesAndStatus();
	}

	public void TransferUnpaidIn(decimal amount)
	{
		if (amount <= 0m || decimal.Round(amount, 2) != amount)
			throw new BusinessException(FeeAdjustmentErrorCodes.SourceLineInvalid);
		this.SetProperty("UnpaidTransferInAmount", UnpaidTransferInAmount + amount);
		this.SetProperty("HasProtectedAssignmentUse", true);
		RecalculateBalancesAndStatus();
	}

	public void ReservePaidCredit(decimal amount)
	{
		if (amount <= 0m || decimal.Round(amount, 2) != amount || amount > AdjustableBalance)
			throw new BusinessException(FeeAdjustmentErrorCodes.SourceExceedsAdjustableBalance)
				.WithData("Requested", amount).WithData("Available", AdjustableBalance);
		this.SetProperty("ReservedPaidCreditAmount", ReservedPaidCreditAmount + amount);
	}

	public void ReleaseReservedPaidCredit(decimal amount)
	{
		if (amount <= 0m || amount > ReservedPaidCreditAmount)
			throw new BusinessException(FeeAdjustmentErrorCodes.SourceExceedsAdjustableBalance);
		this.SetProperty("ReservedPaidCreditAmount", ReservedPaidCreditAmount - amount);
	}

	public void ConsumeReservedPaidCredit(decimal amount)
	{
		if (amount <= 0m || amount > ReservedPaidCreditAmount)
			throw new BusinessException(FeeAdjustmentErrorCodes.SourceExceedsAdjustableBalance);
		this.SetProperty("ReservedPaidCreditAmount", ReservedPaidCreditAmount - amount);
		this.SetProperty("TransferredPaidCreditAmount", TransferredPaidCreditAmount + amount);
		this.SetProperty("HasProtectedAssignmentUse", true);
	}

	public void ReversePayment(decimal amount)
	{
		if (amount <= 0m)
			throw new BusinessException(DueFeeErrorCodes.ReverseAmountMustBePositive)
				.WithData("Amount", amount);

		if (amount > RefundableBalance)
			throw new BusinessException(DueFeeErrorCodes.ReverseExceedsPaidAmount)
				.WithData("Requested", amount)
				.WithData("Available", RefundableBalance);

		PaidAmount -= amount;
		RecalculateBalancesAndStatus();
	}

	public void ApplyConcession(decimal concessionAmount)
	{
		if (concessionAmount <= 0m)
		{
			throw new BusinessException(DueFeeErrorCodes.PaymentAmountMustBePositive)
				.WithData("Amount", concessionAmount);
		}

		var remainingConcessionCapacity = Math.Max(0m, EffectiveObligationAmount - NetAmount);
		if (concessionAmount > remainingConcessionCapacity)
		{
			throw new BusinessException(FinanceConcessionErrorCodes.ConcessionExceedsDueOutstanding)
				.WithData("DueFeeId", Id)
				.WithData("Available", remainingConcessionCapacity)
				.WithData("Requested", concessionAmount);
		}

		ConcessionAmount += concessionAmount;
		this.SetProperty("HasProtectedAssignmentUse", true);
		NetAmount += concessionAmount;
		RecalculateBalancesAndStatus();
	}

	public void ReverseConcession(decimal amount)
	{
		if (amount <= 0m)
		{
			throw new BusinessException(DueFeeErrorCodes.ReverseAmountMustBePositive)
				.WithData("Amount", amount);
		}

		if (amount > ConcessionAmount)
		{
			throw new BusinessException(FinanceConcessionErrorCodes.ReversalExceedsConcessionBalance)
				.WithData("DueFeeId", Id)
				.WithData("Requested", amount)
				.WithData("Available", ConcessionAmount);
		}
		if (ReservedPaidCreditAmount + TransferredPaidCreditAmount > 0m &&
			PaidAmount - RefundedAmount + NetAmount - amount - EffectiveObligationAmount <
			ReservedPaidCreditAmount + TransferredPaidCreditAmount)
			throw new BusinessException(FeeAdjustmentErrorCodes.SourceExceedsAdjustableBalance);

		ConcessionAmount -= amount;
		NetAmount -= amount;
		RecalculateBalancesAndStatus();
	}

	public void ApplyAdjustmentCredit(decimal amount)
	{
		if (amount <= 0m)
		{
			throw new BusinessException(DueFeeErrorCodes.PaymentAmountMustBePositive)
				.WithData("Amount", amount);
		}

		if (amount > OutstandingAmount)
		{
			throw new BusinessException(FeeAdjustmentErrorCodes.TargetExceedsOutstanding)
				.WithData("DueFeeId", Id)
				.WithData("Outstanding", OutstandingAmount)
				.WithData("Requested", amount);
		}

		AdjustmentCreditAmount += amount;
		this.SetProperty("HasProtectedAssignmentUse", true);
		NetAmount += amount;
		RecalculateBalancesAndStatus();
	}

	public Guid? GetOptionalServiceCancellationId() => this.GetProperty<Guid?>("OptionalServiceCancellationId");

	public Guid? GetOptionalServicePeriodId() => this.GetProperty<Guid?>("OptionalServicePeriodId");

	internal void BindOptionalServicePeriod(Guid assignmentId, Guid periodId)
	{
		if (periodId == Guid.Empty || StudentFeeStructureId.HasValue || !PaymentTermInstallmentId.HasValue)
			throw new BusinessException(AssignmentErrorCodes.InvalidInput);
		BindAssignment(assignmentId);
		this.SetProperty("OptionalServicePeriodId", periodId);
		ScheduleInstanceKey = $"service:{periodId:N}:{PaymentTermInstallmentId.Value:N}";
	}

	public decimal GetOptionalServiceCancellationAmount() =>
		GetOptionalServiceCancellationId().HasValue ? OriginalAmount : 0m;

	public bool CanCancelOptionalServiceInstallment(Guid assignmentId, DateOnly lastServiceDate, bool includeZeroAmount = false) =>
		assignmentId != Guid.Empty && StudentFeeStructureId == assignmentId && !IsDeleted && !IsOneTime &&
		(GetOptionalServicePeriodId().HasValue ? ProrationEligibleStartDate ?? CoverageStartDate : CoverageStartDate) is DateTime coverageStart &&
		DateOnly.FromDateTime(coverageStart) > lastServiceDate &&
		!GetOptionalServiceCancellationId().HasValue && !HasProtectedAssignmentUse() &&
		RefundedAmount == 0m && EffectiveObligationAmount == OriginalAmount &&
		(NetPayableAmount > 0m || includeZeroAmount && OriginalAmount == 0m);

	public void CancelOptionalServiceInstallment(Guid assignmentId, Guid requestId, DateOnly lastServiceDate, bool includeZeroAmount = false)
	{
		if (requestId == Guid.Empty || !CanCancelOptionalServiceInstallment(assignmentId, lastServiceDate, includeZeroAmount))
			throw new BusinessException(AssignmentErrorCodes.NoFutureOptionalInstallments);
		// The non-cash credit removes the unused service obligation, including any prepaid portion.
		AdjustmentCreditAmount += NetPayableAmount;
		NetAmount = EffectiveObligationAmount;
		this.SetProperty("HasProtectedAssignmentUse", true);
		this.SetProperty("OptionalServiceCancellationId", requestId);
		RecalculateBalancesAndStatus();
	}

	// Kept in the existing extension column, alongside other owner calculation evidence.
	// This is a non-cash reduction. Original obligation, receipts and paid amounts stay immutable.
	public decimal GetWithdrawalProrationCredit() => this.GetProperty<decimal>("WithdrawalProrationCredit", 0m);
	public Guid? GetWithdrawalProrationSource() => this.GetProperty<Guid?>("WithdrawalProrationSource");
	public string? GetWithdrawalProrationExplanation() => this.GetProperty<string>("WithdrawalProrationExplanation", string.Empty);

	public void ApplyWithdrawalProration(Guid sourceId, decimal credit, string explanation)
	{
		if (sourceId == Guid.Empty || credit < 0m || decimal.Round(credit, 2) != credit ||
			credit > Math.Max(0m, EffectiveObligationAmount - NetAmount) || string.IsNullOrWhiteSpace(explanation))
			throw new BusinessException(ProrationPolicyErrorCodes.AdjustmentConflict);
		if (GetWithdrawalProrationSource().HasValue)
		{
			if (GetWithdrawalProrationSource() == sourceId && GetWithdrawalProrationCredit() == credit) return;
			throw new BusinessException(ProrationPolicyErrorCodes.AdjustmentConflict);
		}
		this.SetProperty("WithdrawalProrationCredit", credit);
		this.SetProperty("HasProtectedAssignmentUse", true);
		this.SetProperty("WithdrawalProrationSource", sourceId);
		this.SetProperty("WithdrawalProrationExplanation", explanation);
		AdjustmentCreditAmount += credit;
		NetAmount += credit;
		RecalculateBalancesAndStatus();
	}

	public void ReverseWithdrawalProration(Guid originalSourceId)
	{
		if (GetWithdrawalProrationSource() != originalSourceId)
			throw new BusinessException(ProrationPolicyErrorCodes.AdjustmentConflict);
		var credit = GetWithdrawalProrationCredit();
		if (credit > AdjustmentCreditAmount || credit > NetAmount)
			throw new BusinessException(ProrationPolicyErrorCodes.AdjustmentConflict);
		if (ReservedPaidCreditAmount + TransferredPaidCreditAmount > 0m &&
			PaidAmount - RefundedAmount + NetAmount - credit - EffectiveObligationAmount <
			ReservedPaidCreditAmount + TransferredPaidCreditAmount)
			throw new BusinessException(ProrationPolicyErrorCodes.AdjustmentConflict);
		AdjustmentCreditAmount -= credit;
		NetAmount -= credit;
		this.RemoveProperty("WithdrawalProrationCredit");
		this.RemoveProperty("WithdrawalProrationSource");
		this.RemoveProperty("WithdrawalProrationExplanation");
		RecalculateBalancesAndStatus();
	}

	private void RecalculateBalancesAndStatus()
	{
		// A refund returns settled cash; it does not create a new fee demand.
		// Only a payment reversal removes settlement from the original obligation.
		OutstandingAmount = Math.Max(0m, EffectiveObligationAmount - PaidAmount - NetAmount);
		Status = OutstandingAmount <= 0m
			? FeeStatus.Paid
			: PaidAmount > 0m || NetAmount > 0m
				? FeeStatus.Partial
				: FeeStatus.Pending;
	}
}
