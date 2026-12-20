using System.Collections.Generic;
using System;
using Volo.Abp.Application.Dtos;

namespace ShikshaMitra.HR.Payroll.Settings;

public class CreateEarningComponentDto
{
	public string Name { get; set; } = string.Empty;
	public string? Description { get; set; }
	public EarningComponentType ComponentType { get; set; }
	public CalculationType CalculationType { get; set; }
	public decimal? Amount { get; set; }
	public decimal? Percentage { get; set; }
	public Guid? SelectedEarningComponentId { get; set; }
	public ComponentDependency DependOn { get; set; }
	public bool VisibleInPayslip { get; set; } = true;
	public int DisplayOrder { get; set; } = 0;
}

public class UpdateEarningComponentDto : CreateEarningComponentDto
{
	public PayrollComponentApplyMode ApplyMode { get; set; } = PayrollComponentApplyMode.SyncedOnly;
	public string? EffectiveMonth { get; set; }
	public string? PreviewHash { get; set; }
}

public class EarningComponentDto : FullAuditedEntityDto<Guid>
{
	public string Name { get; set; } = string.Empty;
	public string? Description { get; set; }
	public EarningComponentType ComponentType { get; set; }
	public CalculationType CalculationType { get; set; }
	public decimal? Amount { get; set; }
	public decimal? Percentage { get; set; }
	public Guid? SelectedEarningComponentId { get; set; }
	public string? SelectedEarningComponentName { get; set; }
	public string? SelectedEarningComponentDescription { get; set; }
	public bool? SelectedEarningComponentVisibleInPayslip { get; set; }
	public ComponentDependency DependOn { get; set; }
	public bool VisibleInPayslip { get; set; }
	public int DisplayOrder { get; set; }
	public bool IsActive { get; set; }
}

public class EarningComponentCreateRequestDto
{
	public string EarningComponentName { get; set; } = string.Empty;
	public string? Description { get; set; }
	public string EarningType { get; set; } = string.Empty;
	public string CalculationType { get; set; } = string.Empty;
	public string CalculationBase { get; set; } = "COMPONENT";
	public decimal? Amount { get; set; }
	public decimal? Percentage { get; set; }
	public Guid? SelectedEarningComponentId { get; set; }
	public bool VisibleInPayslip { get; set; } = true;
}

public class EarningComponentUpdateRequestDto : EarningComponentCreateRequestDto
{
	public string? ApplyMode { get; set; }
	public string? EffectiveMonth { get; set; }
	public string? PreviewHash { get; set; }
}

public class EarningComponentPaginatedResponseDto
{
	public int TotalCount { get; set; }
	public int CurrentPage { get; set; }
	public int PageSize { get; set; }
	public int TotalPages { get; set; }
	public List<EarningComponentResponseDto> Items { get; set; } = new();
}

public class EarningComponentResponseDto
{
	public Guid Id { get; set; }
	public string EarningComponentName { get; set; } = string.Empty;
	public string? Description { get; set; }
	public string EarningType { get; set; } = string.Empty;
	public string CalculationType { get; set; } = string.Empty;
	public string? CalculationBase { get; set; }
	public decimal? Amount { get; set; }
	public decimal? Percentage { get; set; }
	public Guid? SelectedEarningComponentId { get; set; }
	public bool VisibleInPayslip { get; set; }
	public CustomComponentDto? CustomComponent { get; set; }
}
