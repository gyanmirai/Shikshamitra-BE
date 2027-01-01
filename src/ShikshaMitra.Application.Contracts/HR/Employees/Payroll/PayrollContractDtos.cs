using System;
using System.Collections.Generic;
using ShikshaMitra.HR.Payroll.Templates;

namespace ShikshaMitra.HR.Employees.Payroll;

public class PayrollContract
{
	public BankDetailsContract? BankDetails { get; set; }
	public SalaryDetailsContract? SalaryDetails { get; set; }
	public List<SalaryComponentContract>? EarningComponents { get; set; }
	public List<SalaryComponentContract>? DeductionComponents { get; set; }
	public string? PolicyOverrideAction { get; set; }
	public EmployeePayrollPolicyOverrideContract? PolicyOverride { get; set; }
}

public sealed record PayrollBankReview(Guid Id, bool SubmittedByMe, BankDetailsContract Proposed);

public class EmployeePayrollResponse : PayrollContract
{
	public PayrollBankReview? PendingBankReview { get; set; }
	public Guid Id { get; set; }
}

public class BankDetailsContract
{
	public string? BankName { get; set; }
	public string? BranchName { get; set; }
	public string? AccountHolderName { get; set; }
	public string? AccountNumber { get; set; }
	public string? IfscCode { get; set; }
}

/// <summary>
/// Salary / statutory details (OpenAPI SalaryDetails schema).
/// </summary>
public class SalaryDetailsContract
{
	public Guid? PfRuleId { get; set; }
	public string? EpfNumber { get; set; }
	public string? UanNumber { get; set; }
	public string? PunchId { get; set; }
	public decimal? TotalWorkingHourPerMonth { get; set; }
	public string? QuotedSalaryBasis { get; set; }
	public decimal? QuotedMonthlyAmount { get; set; }
	public Guid? SourceSalaryTemplateId { get; set; }
	public Guid? SourceSalaryTemplateVersionId { get; set; }
	public int? SourceSalaryTemplateVersion { get; set; }
	public DateTime? SalaryGeneratedAt { get; set; }
	public bool WasModifiedAfterGeneration { get; set; }
}

public class EmployeePayrollPolicyOverrideContract
{
	public Guid AcademicYearId { get; set; }

	public Guid? AssignmentId { get; set; }

	public Guid PayrollPolicyId { get; set; }

	public Guid AttendancePolicyId { get; set; }

	public Guid LeavePolicyId { get; set; }

	public DateTime EffectiveFrom { get; set; }

	public DateTime? EffectiveTo { get; set; }

	public string? AssignmentReason { get; set; }
	public string? ConfirmationToken { get; set; }
}

public class SalaryComponentContract
{
	public Guid? Id { get; set; }

	public Guid? ComponentId { get; set; }

	public string Name { get; set; } = string.Empty;

	public decimal? Amount { get; set; }

	public bool? IsFixed { get; set; }

	public bool? IsTemp { get; set; }
	public bool? UsesMasterValue { get; set; }

	public DateTime? ApplicableMonth { get; set; }

	public PayrollComponentSemanticType SemanticType { get; set; }

	public Guid? StatutoryRuleId { get; set; }
}
