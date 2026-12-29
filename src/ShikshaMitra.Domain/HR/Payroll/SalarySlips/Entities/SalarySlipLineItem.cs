using ShikshaMitra.HR.Employees.Payroll;

namespace ShikshaMitra.HR.Payroll.SalarySlips;

public class SalarySlipLineItem
{
	public System.Guid? ComponentId { get; set; }
	public System.Guid? SourceLineId { get; set; }
	public string? SemanticType { get; set; }
	[System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
	public int? ClassificationVersion { get; set; }
	[System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
	public string? WageTreatment { get; set; }
	public decimal? FullMonthAmount { get; set; }
	public string? FormulaType { get; set; }
	public decimal? FormulaValue { get; set; }
	public System.Guid? BasisComponentId { get; set; }
	public string Name { get; set; } = string.Empty;

	public decimal Amount { get; set; }

	public string? Description { get; set; }

	public bool IsFixed { get; set; }

	public bool IsTemp { get; set; }

	public SalaryComponentType ComponentType { get; set; }

	public SalaryComponentDependency DependOn { get; set; }

	public SalarySlipLineItem() { }

	public SalarySlipLineItem(
		string name,
		decimal amount,
		string? description = null,
		bool isFixed = true,
		bool isTemp = false,
		SalaryComponentType componentType = SalaryComponentType.Fixed,
		SalaryComponentDependency dependOn = SalaryComponentDependency.None)
	{
		Name = name;
		Amount = amount;
		Description = description;
		IsFixed = isFixed;
		IsTemp = isTemp;
		ComponentType = componentType;
		DependOn = dependOn;
	}
}
