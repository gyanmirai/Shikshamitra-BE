using System;
using Volo.Abp;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.HR.Payroll.Statutory;

/// <summary>Records why an employee needs no TDS in a tax year. It holds until their estimated salary rises.</summary>
public class SalaryTdsDecision : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
	public const int MaxReasonLength = 512;

	public Guid? TenantId { get; private set; }
	public Guid EmployeeId { get; private set; }
	public int TaxYear { get; private set; }
	/// <summary>The payroll month under review when the reason was last recorded, as yyyy-MM.</summary>
	public string RecordedMonth { get; private set; } = string.Empty;
	public decimal EstimatedSalary { get; private set; }
	public string Reason { get; private set; } = string.Empty;

	protected SalaryTdsDecision() { }

	public SalaryTdsDecision(Guid id, Guid? tenantId, Guid employeeId, int taxYear, string month,
		decimal estimatedSalary, string reason) : base(id)
	{
		TenantId = tenantId;
		EmployeeId = employeeId;
		TaxYear = taxYear;
		Record(month, estimatedSalary, reason);
	}

	public void Record(string month, decimal estimatedSalary, string reason)
	{
		if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > MaxReasonLength)
			throw new BusinessException(HRErrorCodes.SalaryTdsDecisionReasonRequired);
		RecordedMonth = month;
		EstimatedSalary = estimatedSalary;
		Reason = reason.Trim();
	}

	public bool Covers(decimal estimatedSalary) => estimatedSalary <= EstimatedSalary;
}
