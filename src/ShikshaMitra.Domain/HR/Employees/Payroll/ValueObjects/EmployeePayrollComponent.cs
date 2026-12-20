using System;
using Volo.Abp.Domain.Entities;

using ShikshaMitra.HR.Payroll.Templates;

namespace ShikshaMitra.HR.Employees.Payroll;

public class EmployeePayrollComponent : Entity<Guid>
{
	[System.ComponentModel.DataAnnotations.Schema.NotMapped]
	public ShikshaMitra.HR.Payroll.Services.PayrollComponentFormula? Formula { get; set; }
	public Guid EmployeeId { get; set; }

	public string Name { get; set; } = string.Empty;

	public Guid? ComponentId { get; set; }

	public string? Description { get; set; }

	public decimal Amount { get; set; }

	public bool IsFixed { get; set; }

	public bool IsTemp { get; set; }

	public DateTime? ApplicableMonth { get; set; }

	public SalaryComponentType ComponentType { get; set; }

	public SalaryComponentDependency? DependOn { get; set; }

	public bool IsEarning { get; set; }

	public bool UsesMasterValue { get; set; }
	public PayrollComponentSemanticType SemanticType { get; set; }
	public Guid? StatutoryRuleId { get; set; }

	public Employee Employee { get; set; } = null!;

	protected EmployeePayrollComponent()
	{
	}

	public EmployeePayrollComponent(
		Guid id,
		Guid employeeId,
		string name,
		Guid? componentId,
		string? description,
		decimal amount,
		bool isFixed,
		bool isTemp,
		DateTime? applicableMonth,
		SalaryComponentType componentType,
		SalaryComponentDependency? dependOn,
		bool isEarning,
		bool usesMasterValue = true,
		PayrollComponentSemanticType semanticType = PayrollComponentSemanticType.Ordinary,
		Guid? statutoryRuleId = null) : base(id)
	{
		EmployeeId = employeeId;
		Name = name;
		ComponentId = componentId;
		Description = description;
		Amount = amount;
		IsFixed = isFixed;
		IsTemp = isTemp;
		ApplicableMonth = applicableMonth;
		ComponentType = componentType;
		DependOn = dependOn;
		IsEarning = isEarning;
		UsesMasterValue = componentId.HasValue && !isTemp && usesMasterValue;
		SemanticType = semanticType;
		StatutoryRuleId = statutoryRuleId;
	}

	public void UpdateComponent(
		string name,
		string? description,
		decimal amount,
		bool isFixed,
		bool isTemp,
		SalaryComponentType componentType,
		SalaryComponentDependency? dependOn,
		bool? usesMasterValue = null)
	{
		Name = name;
		Description = description;
		Amount = amount;
		IsFixed = isFixed;
		IsTemp = isTemp;
		ComponentType = componentType;
		DependOn = dependOn;
		if (usesMasterValue.HasValue)
		{
			UsesMasterValue = ComponentId.HasValue && !isTemp && usesMasterValue.Value;
		}
	}

	public void MarkManualOverride()
	{
		UsesMasterValue = false;
	}

	public void MarkUsesMasterValue()
	{
		UsesMasterValue = ComponentId.HasValue && !IsTemp;
	}
}

