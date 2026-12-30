using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using ClosedXML.Excel;

namespace ShikshaMitra.HR.Payroll.SalaryPayments;

internal static class SalaryBankSheetWorkbook
{
	internal sealed record Details(string SchoolName, string Month, string Reference, DateTime PreparedAt);

	private static readonly string[] Headers =
		["No.", "Staff code", "Account holder name", "Bank", "Branch", "IFSC", "Account number", "Amount (INR)", "Remarks"];

	internal static byte[] Write(Details details, IReadOnlyList<SalaryPaymentReader.Payslip> included,
		IReadOnlyList<SalaryPaymentReader.Payslip> leftOut)
	{
		using var workbook = new XLWorkbook();
		// The first sheet holds only the table so it can be copied into a bank's own template.
		var payments = AddTable(workbook, "Bank sheet", Headers, [6, 14, 30, 26, 22, 14, 24, 16, 26]);
		for (var i = 0; i < included.Count; i++)
		{
			var item = included[i];
			var row = i + 2;
			payments.Cell(row, 1).Value = i + 1;
			Text(payments, row, 2, item.EmployeeCode, item.Bank.Holder, item.Bank.BankName, item.Bank.BranchName,
				item.Bank.Ifsc, item.Bank.Number);
			Amount(payments.Cell(row, 8), item.NetPay);
			Text(payments, row, 9, "Salary " + details.Month);
		}

		var summary = workbook.Worksheets.Add("Summary");
		summary.Column(1).Width = 24;
		summary.Column(2).Width = 60;
		summary.Column(1).Style.Font.Bold = true;
		Text(summary, 1, 1, "School", details.SchoolName);
		Text(summary, 2, 1, "Month", details.Month);
		Text(summary, 3, 1, "Sheet reference", details.Reference);
		Text(summary, 4, 1, "Prepared at (UTC)", details.PreparedAt.ToUniversalTime().ToString("dd-MM-yyyy HH:mm", CultureInfo.InvariantCulture));
		Text(summary, 5, 1, "Staff on this sheet");
		summary.Cell(5, 2).Value = included.Count;
		Text(summary, 6, 1, "Total amount (INR)");
		Amount(summary.Cell(6, 2), included.Sum(x => x.NetPay));
		Text(summary, 7, 1, "Note", "This sheet does not move money. Record each payment in ShikshaMitra after the bank confirms it.");
		summary.Range(1, 2, 7, 2).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Left;
		summary.Cell(7, 2).Style.Alignment.WrapText = true;

		var checks = AddTable(workbook, "Check before paying", ["Staff code", "Name", "Amount (INR)", "On this sheet", "What to check"],
			[14, 30, 16, 14, 70]);
		var checkRow = 2;
		foreach (var item in included.Where(x => x.BankDetailsChanged))
			AddCheck(item, "Yes", "Bank details changed after this payslip was issued. Confirm them with the staff member.");
		foreach (var item in leftOut) AddCheck(item, "No", Describe(item.SheetIssue));

		using var stream = new MemoryStream();
		workbook.SaveAs(stream);
		return stream.ToArray();

		void AddCheck(SalaryPaymentReader.Payslip item, string onSheet, string check)
		{
			Text(checks, checkRow, 1, item.EmployeeCode, item.EmployeeName);
			Amount(checks.Cell(checkRow, 3), item.NetPay);
			Text(checks, checkRow++, 4, onSheet, check);
		}
	}

	private static string Describe(string? issue) => issue switch
	{
		SalaryBankSheetIssues.CorrectionPending => "A payslip correction is pending.",
		SalaryBankSheetIssues.ExceptionPending => "A payment exception is pending.",
		SalaryBankSheetIssues.NothingToPay => "Net pay is zero.",
		SalaryBankSheetIssues.BankDetailsMissing => "Bank details are missing.",
		SalaryBankSheetIssues.AccountHolderMissing => "The account holder name is missing.",
		SalaryBankSheetIssues.AccountNumberInvalid => "The account number is missing or is not 8 to 20 digits.",
		SalaryBankSheetIssues.IfscInvalid => "The IFSC is missing or not valid.",
		_ => "Not selected for this sheet."
	};

	private static IXLWorksheet AddTable(XLWorkbook workbook, string name, string[] headers, double[] widths)
	{
		var sheet = workbook.Worksheets.Add(name);
		Text(sheet, 1, 1, headers);
		sheet.Row(1).Style.Font.Bold = true;
		sheet.SheetView.FreezeRows(1);
		for (var i = 0; i < widths.Length; i++) sheet.Column(i + 1).Width = widths[i];
		return sheet;
	}

	private static void Amount(IXLCell cell, decimal value)
	{
		cell.Value = value;
		cell.Style.NumberFormat.Format = "#,##0.00";
	}

	/// <summary>Writes typed text, so account numbers keep leading zeros and names never become formulas.</summary>
	private static void Text(IXLWorksheet sheet, int row, int firstColumn, params string?[] values)
	{
		for (var i = 0; i < values.Length; i++)
		{
			var cell = sheet.Cell(row, firstColumn + i);
			cell.Style.NumberFormat.Format = "@";
			cell.SetValue(values[i] ?? string.Empty);
		}
	}
}
