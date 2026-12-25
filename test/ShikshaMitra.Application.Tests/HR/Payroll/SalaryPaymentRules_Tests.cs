using System;
using System.Collections.Generic;
using System.IO;
using ClosedXML.Excel;
using ShikshaMitra.HR.Payroll.SalaryPayments;
using ShikshaMitra.HR.Payroll.SalarySlips;
using Shouldly;
using Volo.Abp;
using Xunit;

namespace ShikshaMitra.HR.Payroll;

public class SalaryPaymentRules_Tests
{
	[Theory]
	[InlineData("0012345678", "SBIN0001234", "Holder", 100, false, null)]
	[InlineData("0012345678", "SBIN0001234", "Holder", 100, true, SalaryBankSheetIssues.CorrectionPending)]
	[InlineData("0012345678", "SBIN0001234", "Holder", 0, false, SalaryBankSheetIssues.NothingToPay)]
	[InlineData(null, null, "Holder", 100, false, SalaryBankSheetIssues.BankDetailsMissing)]
	[InlineData(null, "SBIN0001234", "Holder", 100, false, SalaryBankSheetIssues.AccountNumberInvalid)]
	[InlineData("1234567", "SBIN0001234", "Holder", 100, false, SalaryBankSheetIssues.AccountNumberInvalid)]
	[InlineData("12345678\n", "SBIN0001234", "Holder", 100, false, SalaryBankSheetIssues.AccountNumberInvalid)]
	[InlineData("१२३४५६७८", "SBIN0001234", "Holder", 100, false, SalaryBankSheetIssues.AccountNumberInvalid)]
	[InlineData("0012345678", null, "Holder", 100, false, SalaryBankSheetIssues.IfscInvalid)]
	[InlineData("0012345678", "SBIN1001234", "Holder", 100, false, SalaryBankSheetIssues.IfscInvalid)]
	[InlineData("0012345678", "SBIN0001234", null, 100, false, SalaryBankSheetIssues.AccountHolderMissing)]
	public void Only_payable_staff_with_usable_bank_details_reach_the_sheet(string? number, string? ifsc, string? holder,
		int netPay, bool correctionPending, string? expected) =>
		SalaryPaymentReader.FindSheetIssue(netPay, correctionPending, new("Bank", null, holder, number, ifsc)).ShouldBe(expected);

	[Fact]
	public void Bank_details_changed_after_issue_are_flagged()
	{
		var issued = "{\"MaskedAccountNumber\":\"" + SalarySlipProjectionFormatting.MaskAccountNumber("0012345678") + "\",\"IfscCode\":\"SBIN0001234\"}";
		SalaryPaymentReader.DiffersFromPayslip(issued, Account("0012345678", "SBIN0001234")).ShouldBeFalse();
		SalaryPaymentReader.DiffersFromPayslip(issued, Account("0012349999", "SBIN0001234")).ShouldBeTrue();
		SalaryPaymentReader.DiffersFromPayslip(issued, Account("0012345678", "HDFC0001234")).ShouldBeTrue();
		SalaryPaymentReader.DiffersFromPayslip("{\"MaskedAccountNumber\":null}", Account("0012345678", "SBIN0001234")).ShouldBeFalse();
	}

	[Fact]
	public void Workbook_keeps_account_digits_and_never_creates_formulas()
	{
		var item = new SalaryPaymentReader.Payslip(Guid.NewGuid(), Guid.NewGuid(), "+Name", "@CODE", 12345.67m, false, null, null, false,
			false, new("-Bank", "=Branch", "=HYPERLINK(\"x\")", "00012345678901234567", "SBIN0001234"), null, true);
		var bytes = SalaryBankSheetWorkbook.Write(new("=School", "December 2026", "SB-202612-TEST", DateTime.UtcNow), [item], [item]);
		using var workbook = new XLWorkbook(new MemoryStream(bytes));
		foreach (var sheet in workbook.Worksheets) sheet.CellsUsed(x => x.HasFormula).ShouldBeEmpty();
		var row = workbook.Worksheet("Bank sheet").Row(2);
		row.Cell(7).GetString().ShouldBe("00012345678901234567");
		row.Cell(3).GetString().ShouldBe("=HYPERLINK(\"x\")");
		row.Cell(8).GetValue<decimal>().ShouldBe(12345.67m);
		workbook.Worksheet("Check before paying").RowsUsed().ShouldNotBeEmpty();
	}

	[Fact]
	public void The_same_payment_request_is_recognised_and_a_different_one_is_refused()
	{
		var slip = new SalarySlip(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "2026-12", new List<SalarySlipLineItem>(),
			new List<SalarySlipLineItem>(), DateTime.UtcNow);
		slip.FinalizeSlip();
		var paidAt = new DateTimeOffset(2026, 12, 24, 10, 0, 0, TimeSpan.FromHours(5.5)).AddTicks(7);
		var request = Guid.NewGuid();
		slip.HasPayment(paidAt, "NEFT 1", request).ShouldBeFalse();
		slip.RecordPayment(paidAt, " NEFT 1 ", Guid.NewGuid(), request);
		slip.HasPayment(paidAt, "NEFT 1", request).ShouldBeTrue();
		slip.HasPayment(paidAt, "NEFT 2", request).ShouldBeFalse();
		slip.HasPayment(paidAt, "NEFT 1", Guid.NewGuid()).ShouldBeFalse();
		Should.Throw<BusinessException>(() => slip.RecordPayment(paidAt, "NEFT 1", Guid.NewGuid(), Guid.NewGuid()));
	}

	private static SalaryPaymentReader.BankAccount Account(string number, string ifsc) => new("Bank", null, "Holder", number, ifsc);
}
