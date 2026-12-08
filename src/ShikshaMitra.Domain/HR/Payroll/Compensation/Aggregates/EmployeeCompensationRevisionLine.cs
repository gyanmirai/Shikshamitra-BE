using System;
using ShikshaMitra.HR.Employees.Payroll;
using ShikshaMitra.HR.Payroll.Settings;
using ShikshaMitra.HR.Payroll.Templates;
using Volo.Abp;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.HR.Payroll.Compensation;

public class EmployeeCompensationRevisionLine : Entity<Guid>, IMultiTenant
{
	public Guid? TenantId { get; private set; }
	public Guid RevisionId { get; private set; }
	public Guid EmployeeId { get; private set; }
	public Guid? ComponentId { get; private set; }
	public string Name { get; private set; } = string.Empty;
	public string? Description { get; private set; }
	public decimal Amount { get; private set; }
	public bool IsEarning { get; private set; }
	public SalaryComponentType ComponentType { get; private set; }
	public SalaryComponentDependency DependOn { get; private set; }
	public PayrollComponentSemanticType SemanticType { get; private set; }
	public CompensationLineSource Source { get; private set; }
	public int DisplayOrder { get; private set; }

	protected EmployeeCompensationRevisionLine()
	{
	}

	public EmployeeCompensationRevisionLine(
		Guid id,
		Guid? tenantId,
		Guid revisionId,
		Guid employeeId,
		Guid? componentId,
		string name,
		string? description,
		decimal amount,
		bool isEarning,
		PayrollComponentSemanticType semanticType,
		CompensationLineSource source,
		int displayOrder) : base(id)
	{
		if (revisionId == Guid.Empty || employeeId == Guid.Empty || amount < 0m || displayOrder < 0)
		{
			throw new BusinessException("HR:Payroll:CompensationRevisionLineInvalid");
		}

		TenantId = tenantId;
		RevisionId = revisionId;
		EmployeeId = employeeId;
		ComponentId = componentId;
		Name = Check.NotNullOrWhiteSpace(name, nameof(name), 100).Trim();
		Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
		Amount = amount;
		IsEarning = isEarning;
		ComponentType = SalaryComponentType.Fixed;
		DependOn = SalaryComponentDependency.None;
		SemanticType = semanticType;
		Source = source;
		DisplayOrder = displayOrder;
	}
}
