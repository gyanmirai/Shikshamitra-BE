namespace ShikshaMitra.HR.Payroll.SalarySlips;

public class SalarySlipLineItemDto
{
	public System.Guid? ComponentId { get; set; }
	public System.Guid? SourceLineId { get; set; }
	public string? SemanticType { get; set; }
	[System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
	public int? ClassificationVersion { get; set; }
	[System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
	public string? WageTreatment { get; set; }
	public decimal? FullMonthAmount { get; set; }
	public string Name { get; set; } = string.Empty;
	public decimal Amount { get; set; }
	public string? Description { get; set; }
	public bool IsFixed { get; set; }
	public bool IsTemp { get; set; }
	public string ComponentType { get; set; } = string.Empty;
	public string DependOn { get; set; } = string.Empty;
}
