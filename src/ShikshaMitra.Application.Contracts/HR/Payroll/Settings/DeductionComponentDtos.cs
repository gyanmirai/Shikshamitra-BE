using System.Collections.Generic;
using System;
using Volo.Abp.Application.Dtos;

namespace ShikshaMitra.HR.Payroll.Settings;

public class CreateDeductionComponentDto
{
	public string Name { get; set; } = string.Empty;
	public string? Description { get; set; }
	public DeductionComponentType ComponentType { get; set; }
	public CalculationType CalculationType { get; set; }
	public decimal? Amount { get; set; }
	public decimal? Percentage { get; set; }
	public Guid? SelectedDeductionComponentId { get; set; }
	public ComponentDependency DependOn { get; set; }
	public bool VisibleInPayslip { get; set; } = true;
	public int DisplayOrder { get; set; } = 0;
}

public class UpdateDeductionComponentDto : CreateDeductionComponentDto
{
	public PayrollComponentApplyMode ApplyMode { get; set; } = PayrollComponentApplyMode.SyncedOnly;
	public string? EffectiveMonth { get; set; }
	public string? PreviewHash { get; set; }
}

public class DeductionComponentDto : FullAuditedEntityDto<Guid>
{
	public string Name { get; set; } = string.Empty;
	public string? Description { get; set; }
	public DeductionComponentType ComponentType { get; set; }
	public CalculationType CalculationType { get; set; }
	public decimal? Amount { get; set; }
	public decimal? Percentage { get; set; }
	public Guid? SelectedDeductionComponentId { get; set; }
	public string? SelectedDeductionComponentName { get; set; }
	public string? SelectedDeductionComponentDescription { get; set; }
	public bool? SelectedDeductionComponentVisibleInPayslip { get; set; }
	public string? SelectedDeductionComponentSource { get; set; }
	public ComponentDependency DependOn { get; set; }
	public bool VisibleInPayslip { get; set; }
	public int DisplayOrder { get; set; }
	public bool IsActive { get; set; }
}

public class DeductionComponentCreateRequestDto
{
	public string DeductionComponentName { get; set; } = string.Empty;
	public string? Description { get; set; }
	public string DeductionType { get; set; } = string.Empty;
	public string CalculationType { get; set; } = string.Empty;
	public string CalculationBase { get; set; } = "COMPONENT";
	public decimal? Amount { get; set; }
	public decimal? Percentage { get; set; }
	public Guid? SelectedDeductionComponentId { get; set; }
	public bool VisibleInPayslip { get; set; } = true;
}

public class DeductionComponentUpdateRequestDto : DeductionComponentCreateRequestDto
{
	public string? ApplyMode { get; set; }
	public string? EffectiveMonth { get; set; }
	public string? PreviewHash { get; set; }
}

public class DeductionComponentPaginatedResponseDto
{
	public int TotalCount { get; set; }
	public int CurrentPage { get; set; }
	public int PageSize { get; set; }
	public int TotalPages { get; set; }
	public List<DeductionComponentResponseDto> Items { get; set; } = new();
}

public class DeductionComponentResponseDto
{
	public Guid Id { get; set; }
	public string DeductionComponentName { get; set; } = string.Empty;
	public string? Description { get; set; }
	public string DeductionType { get; set; } = string.Empty;
	public string CalculationType { get; set; } = string.Empty;
	public string? CalculationBase { get; set; }
	public decimal? Amount { get; set; }
	public decimal? Percentage { get; set; }
	public Guid? SelectedDeductionComponentId { get; set; }
	public bool VisibleInPayslip { get; set; }
	public CustomComponentDto? CustomComponent { get; set; }
}

public class CustomComponentDto
{
	public Guid Id { get; set; }
	public string ComponentName { get; set; } = string.Empty;
	public string ComponentOf { get; set; } = string.Empty;
	public string? Description { get; set; }
	public bool VisibleInPayslip { get; set; }
}
