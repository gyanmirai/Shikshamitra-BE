using System;
using System.Collections.Generic;
using System.Linq;
using ShikshaMitra.Application.Finance.Fees.Receipts;
using ShikshaMitra.Finance.Fees.Collections.Dtos;

namespace ShikshaMitra.Finance.Fees.Collections;

public partial class CollectFeeWorkflow
{
	private static List<ReceiptDocumentLine> CaptureReceiptLines(FeeReceiptPreviewInput input,
		DueFeeValidationContext fees, ChargeValidationContext charges, LateFeeValidationContext lateFees)
	{
		var lines = input.DueFeePayments.Select(payment =>
		{
			var due = fees.DueFeeMap[payment.DueFeeId];
			var amount = (decimal)payment.Amount;
			return ReceiptCollectionSnapshot.FeeLine(due, fees.FeeHeadMap[payment.FeeHeadId].Name, amount);
		}).ToList();
		foreach (var payment in input.ChargePayments)
		{
			var charge = charges.ChargeMap[payment.ChargeId];
			var payable = charges.PayableChargeMap[payment.ChargeId];
			var pending = (decimal)charges.PendingChargeMap[payment.ChargeId];
			var amount = (decimal)payment.Amount;
			lines.Add(new(string.IsNullOrWhiteSpace(charge.ChargeName) ? charge.PurposeDescription : charge.ChargeName,
				"—", payable, payable - pending + amount, Math.Max(0m, pending - amount), amount, IsCharge: true));
		}
		foreach (var payment in input.LateFeePayments)
		{
			var due = lateFees.DueFeeMap[payment.DueFeeId];
			var balance = lateFees.Balances[payment.DueFeeId];
			var amount = (decimal)payment.Amount;
			lines.Add(new("Late fees", ClassicReceiptPdfRenderer.Period(due.CoverageStartDate, due.CoverageEndDate,
				due.GetDisplayInstallmentLabel()), balance.Total - balance.WaivedAmount, balance.PaidAmount + amount,
				Math.Max(0m, balance.PendingAmount - amount), amount, IsCharge: true));
		}
		return lines;
	}
}
