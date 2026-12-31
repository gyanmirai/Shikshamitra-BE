using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FluentValidation;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.HR.Payroll.Statutory;

public sealed record EsiAttentionDto(int EmployeesNeedingAttention, bool HasEarningClassificationIssue);

public class StatutoryImpactPreviewRequestDto
{
	public EsiConfigurationDraftDto? ConfigurationDraft { get; set; }
	private string? _search;
	private int _pageSize = 25;

	public string MonthYear { get; set; } = string.Empty;
	public string? Search
	{
		get => _search;
		set => _search = value?.Trim();
	}
	public string Coverage { get; set; } = "all";
	public string Readiness { get; set; } = "all";
	public List<string> EnrollmentStatuses { get; set; } = [];
	public int Page { get; set; }
	public int PageSize
	{
		get => _pageSize;
		set => _pageSize = Math.Min(100, value);
	}
	public string SortBy { get; set; } = "employeeName";
	public string SortDirection { get; set; } = "asc";
}

public class ActivateStatutorySchemeDto
{
	public string MonthYear { get; set; } = string.Empty;
	public string PreviewFingerprint { get; set; } = string.Empty;
}

public class StatutoryIssueDto
{
	public string Code { get; set; } = string.Empty;
	public string Severity { get; set; } = "blocking";
	public string Title { get; set; } = string.Empty;
	public string Message { get; set; } = string.Empty;
	public string ResolutionTarget { get; set; } = "general";
	public int AffectedEmployeeCount { get; set; }
}

public class EmployeeStatutoryImpactDto
{
	public decimal EligibilityWages { get; set; }
	public decimal EmployeePercentage { get; set; }
	public decimal EmployerPercentage { get; set; }
	public EsiCalculationSettings CalculationSettings { get; set; } = new();
	public Guid EmployeeId { get; set; }
	public string EmployeeIdentifier { get; set; } = string.Empty;
	public string EmployeeName { get; set; } = string.Empty;
	public bool IsCovered { get; set; }
	public bool CanCalculate { get; set; }
	public string CoverageDecisionCode { get; set; } = string.Empty;
	public string CoverageDecisionLabel { get; set; } = string.Empty;
	public decimal StatutoryWages { get; set; }
	public decimal WageCeiling { get; set; }
	public decimal EmployeeContribution { get; set; }
	public decimal EmployerContribution { get; set; }
	public decimal GovernmentContribution { get; set; }
	public string EnrollmentStatus { get; set; } = nameof(EmployeeStatutoryEnrollmentStatus.PendingReview);
	public string WageCeilingCategory { get; set; } = nameof(StatutoryWageCeilingCategory.Standard);
	public string? InsuranceNumber { get; set; }
	public DateTime? ContributionPeriodEnd { get; set; }
	public List<StatutoryIssueDto> Issues { get; set; } = [];
}

public class StatutoryImpactSummaryDto
{
	public int EmployeesNeedingAttention { get; set; }
	public int EmployeeCount { get; set; }
	public int CoveredEmployeeCount { get; set; }
	public decimal EmployeeContributionTotal { get; set; }
	public decimal EmployerContributionTotal { get; set; }
	public decimal GovernmentContributionTotal { get; set; }
	public bool CanActivate { get; set; }
	public List<StatutoryIssueDto> BlockingIssues { get; set; } = [];
}

public class StatutoryImpactPreviewDto
{
	public string SchemeCode { get; set; } = StatutorySchemeCodes.EmployeeStateInsurance;
	public string MonthYear { get; set; } = string.Empty;
	public StatutoryImpactSummaryDto Summary { get; set; } = new();
	public int TotalCount { get; set; }
	public int Page { get; set; }
	public int PageSize { get; set; }
	public List<EmployeeStatutoryImpactDto> Items { get; set; } = [];
	public DateTime GeneratedAtUtc { get; set; }
	public string PreviewFingerprint { get; set; } = string.Empty;
}
