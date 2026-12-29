using System;
using System.Text;
using System.Text.Json;
using ShikshaMitra.Employees;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.HR.Payroll.SalarySlips;

public sealed class SalaryPaymentProtection : ISalaryPaymentProtection, ITransientDependency
{
	public string BankRevision(Guid schoolId, Guid documentId, Guid employeeId, Guid? actor, Guid? exceptionId,
		string? bankName, string? branch, string? holder, string? account, string? ifsc) =>
		EmployeeFieldProtection.Current.Lookup(schoolId, "SalaryPayment.Payee.v1",
			JsonSerializer.Serialize(new
			{
				documentId, employeeId, actor, exceptionId,
				bank = Clean(bankName), branch = Clean(branch), holder = Clean(holder),
				account = Clean(account), ifsc = Clean(ifsc)?.ToUpperInvariant()
			}));

	public string BatchFingerprint(Guid schoolId, string value) =>
		EmployeeFieldProtection.Current.Lookup(schoolId, "SalaryPayment.Batch.v1", value);

	public string Protect(Guid schoolId, Guid exceptionId, string field, string value) =>
		Convert.ToBase64String(EmployeeFieldProtection.Current.Encrypt(schoolId,
			$"SalaryPayment.Exception.{exceptionId:N}.{field}", Encoding.UTF8.GetBytes(value)));

	public string Read(Guid schoolId, Guid exceptionId, string field, string value) =>
		EmployeeFieldProtection.Current.ReadText(schoolId, $"SalaryPayment.Exception.{exceptionId:N}.{field}", value);

	private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
