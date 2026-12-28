using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using ShikshaMitra.HR.Employees.Payroll;
using ShikshaMitra.HR.Payroll.SalarySlips;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Users;

namespace ShikshaMitra.HR.Payroll.SalaryPayments;

/// <summary>Reads the latest issued payslips of one month with the bank details needed to pay them.</summary>
public partial class SalaryPaymentReader(
	IRepository<PayslipDocument, Guid> documents,
	ISalarySlipRepository slips,
	IRepository<PayslipCorrection, Guid> corrections,
	IEmployeePayrollDetailsRepository bankDetails,
	SalarySlipAccessService access,
	IAsyncQueryableExecuter query,
	ICurrentTenant tenant,
	ICurrentUser user) : ITransientDependency
{
	internal sealed record BankAccount(string? BankName, string? BranchName, string? Holder, string? Number, string? Ifsc);
	internal sealed record Payslip(Guid DocumentId, Guid EmployeeId, string EmployeeName, string? EmployeeCode, decimal NetPay,
		bool IsPaid, DateTimeOffset? PaidAt, string? PaymentReference, bool IsOwn, bool CorrectionPending, BankAccount Bank,
		string? SheetIssue, bool BankDetailsChanged);

	internal async Task<List<Payslip>> ReadAsync(string month)
	{
		var staff = await access.GetIssuedHistoryEmployeesAsync();
		var tenantId = tenant.Id;
		var actor = user.Id;
		var issued = (await documents.GetQueryableAsync()).Where(x => x.TenantId == tenantId && x.MonthYear == month);
		var finalized = (await slips.GetQueryableAsync()).Where(x => x.TenantId == tenantId && x.MonthYear == month &&
			(x.Status == SalarySlipStatus.Finalized || x.Status == SalarySlipStatus.Paid));
		var rows = await query.ToListAsync(
			from document in issued
			join slip in finalized on document.SalarySlipId equals slip.Id
			join employee in staff on document.EmployeeId equals employee.Id
			where document.EmployeeId == slip.EmployeeId &&
				!issued.Any(newer => newer.SalarySlipId == document.SalarySlipId && newer.Revision > document.Revision)
			orderby employee.FirstName, employee.LastName, document.Id
			select new
			{
				document.Id, SlipId = slip.Id, document.EmployeeId, employee.FirstName, employee.LastName, employee.EmployeeCode,
				slip.NetSalary, slip.Status, slip.PaidAt, slip.PaymentReference, IsOwn = actor != null && employee.UserId == actor
			});
		if (rows.Count == 0) return [];

		var employeeIds = rows.Select(x => x.EmployeeId).ToList();
		var accounts = (await query.ToListAsync((await bankDetails.GetQueryableAsync())
				.Where(x => employeeIds.Contains(x.EmployeeId))
				.Select(x => new { x.EmployeeId, x.BankName, x.BranchName, x.AccountHolderName, x.AccountNumber, x.IfscCode })))
			.ToDictionary(x => x.EmployeeId, x => new BankAccount(Clean(x.BankName), Clean(x.BranchName),
				Clean(x.AccountHolderName), Clean(x.AccountNumber), Clean(x.IfscCode)?.ToUpperInvariant()));
		var unpaid = rows.Where(x => x.Status == SalarySlipStatus.Finalized).ToList();
		var pending = await ReadPendingCorrectionsAsync(unpaid.Select(x => x.SlipId).ToList());
		var unpaidIds = unpaid.Select(x => x.Id).ToList();
		// Issued facts are encrypted, so read them only for payslips that can still be paid.
		var facts = (await query.ToListAsync(issued.Where(x => unpaidIds.Contains(x.Id))
			.Select(x => new { x.Id, x.FactsJson }))).ToDictionary(x => x.Id, x => x.FactsJson);

		return rows.Select(row =>
		{
			var account = accounts.GetValueOrDefault(row.EmployeeId) ?? new BankAccount(null, null, null, null, null);
			var isPaid = row.Status == SalarySlipStatus.Paid;
			var correctionPending = pending.Contains(row.SlipId);
			return new Payslip(row.Id, row.EmployeeId, $"{row.FirstName} {row.LastName}".Trim(), row.EmployeeCode, row.NetSalary,
				isPaid, row.PaidAt, row.PaymentReference, row.IsOwn, correctionPending, account,
				isPaid ? null : FindSheetIssue(row.NetSalary, correctionPending, account),
				!isPaid && facts.TryGetValue(row.Id, out var json) && DiffersFromPayslip(json, account));
		}).ToList();
	}

	internal async Task<HashSet<Guid>> ReadPendingCorrectionsAsync(List<Guid> slipIds) =>
		(await query.ToListAsync((await corrections.GetQueryableAsync())
			.Where(x => slipIds.Contains(x.SalarySlipId) &&
				(x.Status == "DRAFT" || x.Status == "CALCULATED" || x.Status == "REVIEWED"))
			.Select(x => x.SalarySlipId))).ToHashSet();

	internal static string? FindSheetIssue(decimal netPay, bool correctionPending, BankAccount account)
	{
		if (correctionPending) return SalaryBankSheetIssues.CorrectionPending;
		if (netPay <= 0) return SalaryBankSheetIssues.NothingToPay;
		if (account.Number is null && account.Ifsc is null) return SalaryBankSheetIssues.BankDetailsMissing;
		if (account.Number is null || !AccountNumberPattern().IsMatch(account.Number)) return SalaryBankSheetIssues.AccountNumberInvalid;
		if (account.Ifsc is null || !IfscPattern().IsMatch(account.Ifsc)) return SalaryBankSheetIssues.IfscInvalid;
		return account.Holder is null ? SalaryBankSheetIssues.AccountHolderMissing : null;
	}

	/// <summary>A payslip issued without bank details has nothing to compare with.</summary>
	internal static bool DiffersFromPayslip(string factsJson, BankAccount account)
	{
		using var facts = JsonDocument.Parse(factsJson);
		var issuedNumber = Text(nameof(SalarySlipDto.MaskedAccountNumber));
		if (issuedNumber is null) return false;
		return issuedNumber != SalarySlipProjectionFormatting.MaskAccountNumber(account.Number) ||
			!string.Equals(Text(nameof(SalarySlipDto.IfscCode)), account.Ifsc, StringComparison.OrdinalIgnoreCase);

		string? Text(string name) => facts.RootElement.TryGetProperty(name, out var value) &&
			value.ValueKind == JsonValueKind.String ? Clean(value.GetString()) : null;
	}

	private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

	[GeneratedRegex(@"\A[0-9]{8,20}\z")] private static partial Regex AccountNumberPattern();
	[GeneratedRegex(@"\A[A-Z]{4}0[A-Z0-9]{6}\z")] private static partial Regex IfscPattern();
}
