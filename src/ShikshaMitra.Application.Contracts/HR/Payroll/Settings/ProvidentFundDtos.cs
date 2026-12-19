using System.Collections.Generic;
using System;
using Volo.Abp.Application.Dtos;

namespace ShikshaMitra.HR.Payroll.Settings;

public class CreateUpdateProvidentFundDto
{
	public string Name { get; set; } = string.Empty;

	public string Code { get; set; } = string.Empty;

	public decimal EmployeePercentage { get; set; }
	public decimal EmployerPercentage { get; set; }
	public PfContributionBasis ContributionBasis { get; set; } = PfContributionBasis.Basic;
	public decimal? WageCeiling { get; set; }
	public DateTime EffectiveFrom { get; set; } = new(2022, 4, 1);
	public DateTime? EffectiveTo { get; set; }
	public bool IsActive { get; set; } = true;
}

public class ProvidentFundDto : AuditedEntityDto<Guid>
{
	public string Code { get; set; } = string.Empty;

	public string Name { get; set; } = string.Empty;

	public decimal EmployeePercentage { get; set; }
	public decimal EmployerPercentage { get; set; }
	public PfContributionBasis ContributionBasis { get; set; }
	public decimal? WageCeiling { get; set; }
	public DateTime EffectiveFrom { get; set; }
	public DateTime? EffectiveTo { get; set; }
	public bool IsActive { get; set; }
	public int Version { get; set; }
}

public class PfRuleCreateResponseDto
{
	public Guid Id { get; set; }
	public DateTime CreatedAt { get; set; }
}

public class PfRuleUpdateResponseDto
{
	public Guid Id { get; set; }
	public DateTime UpdatedAt { get; set; }
}

public class PfRuleResponseDto
{
	public Guid Id { get; set; }
	public string Name { get; set; } = string.Empty;

	public string Code { get; set; } = string.Empty;

	public decimal EmployeePercentage { get; set; }
	public decimal EmployerPercentage { get; set; }
	public PfContributionBasis ContributionBasis { get; set; }
	public decimal? WageCeiling { get; set; }
	public DateTime EffectiveFrom { get; set; }
	public DateTime? EffectiveTo { get; set; }
	public bool IsActive { get; set; }
	public int Version { get; set; }
	public DateTime CreatedAt { get; set; }



	public DateTime? UpdatedAt { get; set; }
}

public class PaginatedPfRuleResponseDto
{
	public int TotalCount { get; set; }
	public int CurrentPage { get; set; }
	public int PageSize { get; set; }
	public int TotalPages { get; set; }
	public List<PfRuleResponseDto> Items { get; set; } = new();
}
