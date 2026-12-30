using System;

namespace ShikshaMitra.HR.Payroll.SalarySlips;

/// <summary>Uses the school's HR field keys for payee comparisons and confidential settlement records.</summary>
public interface ISalaryPaymentProtection
{
	string BankRevision(Guid schoolId, Guid documentId, Guid employeeId, Guid? actor, Guid? exceptionId,
		string? bankName, string? branch, string? holder, string? account, string? ifsc);
	string BatchFingerprint(Guid schoolId, string value);

	string Protect(Guid schoolId, Guid exceptionId, string field, string value);
	string Read(Guid schoolId, Guid exceptionId, string field, string value);
}
