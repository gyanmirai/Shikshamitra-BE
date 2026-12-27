using System;
using System.Collections.Generic;
using System.Linq;
using ShikshaMitra.HR.Payroll.Settings;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.HR.Payroll.SalarySlips;

public partial class SalarySlip
{
	public void FinalizeSlip()
	{
		if (IsImmutable())
			throw new InvalidOperationException("Salary slip is already finalized");
		Status = SalarySlipStatus.Finalized;
	}

	public void LinkPayrollExpense(Guid expenseId, Guid bankAccountId)
	{
		if (IsImmutable() || expenseId == Guid.Empty || bankAccountId == Guid.Empty)
			throw new Volo.Abp.BusinessException(HRErrorCodes.PayslipConflict);
		PayrollExpenseId = expenseId;
		PayrollBankAccountId = bankAccountId;
	}

	public void UpdateRemarks(string? remarks)
	{
		if (IsImmutable())
			throw new InvalidOperationException("Cannot update finalized or paid salary slip");

		Remarks = remarks;
	}

	internal void BeginUnpaidCorrection()
	{
		EnsureNoPaymentException();
		if (Status != SalarySlipStatus.Finalized)
			throw new Volo.Abp.BusinessException(HRErrorCodes.PayslipConflict);
		Status = SalarySlipStatus.Draft;
	}

	/// <summary>True when this exact payment request is already recorded, so a retry is safe.</summary>
	public bool HasPayment(DateTimeOffset paidAt, string reference, Guid requestId) =>
		Status == SalarySlipStatus.Paid && PaymentRequestId == requestId &&
		PaidAt == ToStoredPrecision(paidAt) && PaymentReference == reference.Trim();

	private static DateTimeOffset ToStoredPrecision(DateTimeOffset value)
	{
		var utc = value.ToUniversalTime();
		return new DateTimeOffset(utc.Ticks - utc.Ticks % 10, TimeSpan.Zero);
	}

	public void RecordPayment(DateTimeOffset paidAt, string reference, Guid actor, Guid requestId)
	{
		EnsureNoPaymentException();
		if (string.IsNullOrWhiteSpace(reference)) throw new Volo.Abp.BusinessException(HRErrorCodes.PayslipConflict);
		if (HasPayment(paidAt, reference, requestId)) return;
		if (Status != SalarySlipStatus.Finalized || string.IsNullOrWhiteSpace(reference) || reference.Trim().Length > 200 ||
			actor == Guid.Empty || requestId == Guid.Empty)
			throw new Volo.Abp.BusinessException(HRErrorCodes.PayslipConflict);
		PaidAt = ToStoredPrecision(paidAt);
		PaymentReference = reference.Trim();
		PaymentRecordedBy = actor;
		PaymentRequestId = requestId;
		Status = SalarySlipStatus.Paid;
	}

	internal void UpdateLineItems(
		List<SalarySlipLineItem> earnings,
		List<SalarySlipLineItem> deductions,
		DateTime processedDate)
	{
		if (IsImmutable())
			throw new InvalidOperationException("Cannot update finalized or paid salary slip");

		Earnings = earnings ?? new List<SalarySlipLineItem>();
		Deductions = deductions ?? new List<SalarySlipLineItem>();
		ProcessedDate = processedDate;
		RecalculateTotals();
	}
}
