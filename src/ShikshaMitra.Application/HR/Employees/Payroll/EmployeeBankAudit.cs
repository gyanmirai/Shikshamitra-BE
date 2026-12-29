using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using ShikshaMitra.HR.Audit;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.SalarySlips;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.HR.Employees.Payroll;

public class EmployeeBankAudit(HrAuditWriter audit, IPayrollInputRevisionStore fence) : ITransientDependency
{
	internal sealed class Before(EmployeePayrollDetails? details)
	{
		internal readonly string? AccountNumber = details?.AccountNumber;
		internal readonly string? AccountHolder = details?.AccountHolderName;
		internal readonly string? Bank = details?.BankName;
		internal readonly string? Branch = details?.BranchName;
		internal readonly string? RoutingCode = details?.IfscCode;
	}

	internal Task RecordRevealAsync(Guid employeeId) =>
		audit.WriteAsync(null, "employee_bank", employeeId, "Staff bank account", "revealed",
			"Staff bank account number viewed.");

	internal async Task RecordBankSheetAsync(IReadOnlyList<(Guid EmployeeId, Guid DocumentId, bool Changed)> rows,
		string month, string reference)
	{
		foreach (var row in rows)
			await audit.WriteAsync(null, "employee_bank", row.EmployeeId, "Staff bank account", "revealed",
				$"Staff bank account number included in the {month} salary bank sheet.",
				context: new { row.DocumentId, changedDetailsConfirmed = row.Changed }, correlationId: reference);
	}

	internal async Task RecordAsync(Guid employeeId, Before before, EmployeePayrollDetails after)
	{
		var changes = new List<HrAuditChangedFieldDto>();
		if (before.AccountNumber != after.AccountNumber)
			changes.Add(new HrAuditChangedFieldDto
			{
				Field = "accountNumber",
				OldValue = SalarySlipProjectionFormatting.MaskAccountNumber(before.AccountNumber),
				NewValue = SalarySlipProjectionFormatting.MaskAccountNumber(after.AccountNumber)
			});

		// Other fields record the fact of a change only. Never serialize the input.
		if (before.AccountHolder != after.AccountHolderName) changes.Add(new() { Field = "accountHolderName" });
		if (before.Bank != after.BankName) changes.Add(new() { Field = "bankName" });
		if (before.Branch != after.BranchName) changes.Add(new() { Field = "branchName" });
		if (before.RoutingCode != after.IfscCode) changes.Add(new() { Field = "ifscCode" });
		if (changes.Count == 0) return;
		// Bank edits and sheet exports must agree on which destination was current at handoff.
		await fence.LockSchoolAsync();
		await audit.WriteAsync(null, "employee_bank", employeeId,
			"Staff bank account", "updated", "Staff bank details changed.", changedFields: changes);
	}
}
