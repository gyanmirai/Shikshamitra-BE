using System;
using System.Collections.Generic;
using System.Linq;

namespace ShikshaMitra.HR.Payroll.SalaryPayments;

internal static class SalaryPaymentLabels
{
	internal const string Confirmed = "Payment confirmed";
	internal const string Unpaid = "Confirmed unpaid";
	internal const string Returned = "Transfer returned";
	internal const string Incorrect = "Incorrect payment";
	internal const string Unknown = "Transfer status unknown";
	internal const string None = "No exception";

	internal static string Review(SalaryPaymentExceptionDto? item) => item switch
	{
		{ Resolution: "CONFIRMED" } => Confirmed,
		{ Resolution: "UNPAID" } => Unpaid,
		{ Kind: "RETURNED" } => Returned,
		{ Kind: "INCORRECT" } => Incorrect,
		{ Kind: "UNKNOWN" } => Unknown,
		_ => None
	};

	private static readonly Dictionary<string, string> Issues = new()
	{
		[SalaryBankSheetIssues.ExceptionPending] = "Awaiting payment review",
		[SalaryBankSheetIssues.CorrectionPending] = "Correction pending",
		[SalaryBankSheetIssues.NothingToPay] = "Net pay is zero",
		[SalaryBankSheetIssues.BankDetailsMissing] = "Bank details missing",
		[SalaryBankSheetIssues.AccountHolderMissing] = "Account holder name missing",
		[SalaryBankSheetIssues.AccountNumberInvalid] = "Check account number",
		[SalaryBankSheetIssues.IfscInvalid] = "Check IFSC"
	};

	internal static readonly HashSet<string> Sheets = [.. Issues.Values, "Ready", "Review required"];
	internal static string Sheet(string? issue) => issue == null ? "Ready" : Issues[issue];

	internal static string Account(string? bank, string? masked, string? ifsc) =>
		string.Join(", ", new[] { bank, masked, ifsc }.Where(x => !string.IsNullOrWhiteSpace(x)));
}
