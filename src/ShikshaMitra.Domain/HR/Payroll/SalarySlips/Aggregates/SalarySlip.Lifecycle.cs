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

	public void UpdateRemarks(string? remarks)
	{
		if (IsImmutable())
			throw new InvalidOperationException("Cannot update finalized or paid salary slip");

		Remarks = remarks;
	}

	internal void BeginUnpaidCorrection()
	{
		if (Status != SalarySlipStatus.Finalized)
			throw new Volo.Abp.BusinessException(HRErrorCodes.PayslipConflict);
		Status = SalarySlipStatus.Draft;
	}

	public void RecordPayment(DateTimeOffset paidAt, string reference, Guid actor, Guid requestId)
	{
		if (string.IsNullOrWhiteSpace(reference)) throw new Volo.Abp.BusinessException(HRErrorCodes.PayslipConflict);
		// PostgreSQL stores microseconds; normalize before both persisting and comparing a retry.
		var utc = paidAt.ToUniversalTime();
		paidAt = new DateTimeOffset(utc.Ticks - utc.Ticks % 10, TimeSpan.Zero);
		if (Status == SalarySlipStatus.Paid && PaymentRequestId == requestId && PaidAt == paidAt && PaymentReference == reference.Trim())
			return;
		if (Status != SalarySlipStatus.Finalized || string.IsNullOrWhiteSpace(reference) || reference.Trim().Length > 200 ||
			actor == Guid.Empty || requestId == Guid.Empty)
			throw new Volo.Abp.BusinessException(HRErrorCodes.PayslipConflict);
		PaidAt = paidAt.ToUniversalTime();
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
