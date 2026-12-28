using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Threading.Tasks;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.HR.ProfessionalManagement;

public record AppraisalYearDto(Guid Id, string Name, DateOnly StartsOn, DateOnly EndsOn);
public record AppraisalStaffDto(Guid Id, Guid UserId, string Name, string Code);
public record AppraisalContributorInput(Guid EmployeeId, string Relationship);
public record AppraisalAssignmentInput(Guid EmployeeId, Guid ReviewerId, AppraisalContributorInput[]? Contributors = null);
public record AppraisalResultDto(Guid Id);
public record AppraisalHistoryDto(string Action, DateTimeOffset At);

public class AppraisalAssignmentsInput
{
	[Required, MinLength(1), MaxLength(100)] public AppraisalAssignmentInput[] Assignments { get; set; } = [];
}

public class AppraisalCycleInput : AppraisalAssignmentsInput
{
	[Range(1, 4)] public int ApprovalLevels { get; set; } = 1;
	public Guid AcademicYearId { get; set; }
	[Required, StringLength(160)] public string Name { get; set; } = "";
	public DateOnly StartsOn { get; set; }
	public DateOnly EndsOn { get; set; }
	[Required, MinLength(1), MaxLength(20)] public AppraisalCriterion[] Criteria { get; set; } = [];
}

public class AppraisalListInput
{
	public Guid AcademicYearId { get; set; }
	[StringLength(160)] public string? Search { get; set; }
	[Range(0, 100000)] public int SkipCount { get; set; }
	[Range(1, 100)] public int MaxResultCount { get; set; } = 25;
}

public class AppraisalStaffListInput : AppraisalListInput
{
	public Guid? ExcludeCycleId { get; set; }
}

public class AppraisalColumnFilter
{
	[Required, StringLength(32)] public string Column { get; set; } = "";
	[Required, StringLength(16)] public string Type { get; set; } = "";
	[Required, StringLength(160)] public string Value { get; set; } = "";
}

public class AppraisalReviewListInput : AppraisalListInput
{
	public Guid? CycleId { get; set; }
	[StringLength(32)] public string? SortBy { get; set; }
	public bool Descending { get; set; }
	[MaxLength(20)] public AppraisalColumnFilter[] Filters { get; set; } = [];
	[StringLength(32)] public string? Status { get; set; }
}

public class AppraisalCommand
{
	[Range(1, int.MaxValue)] public int ExpectedRevision { get; set; }
}

public class AppraisalReassignmentInput : AppraisalCommand
{
	public Guid ReviewerId { get; set; }
	[Required, StringLength(2000)] public string Reason { get; set; } = "";
}

public class AppraisalReflectionInput : AppraisalCommand
{
	[Required, StringLength(2000)] public string Reflection { get; set; } = "";
}

public class AppraisalApprovalInput : AppraisalCommand
{
	[Required, StringLength(2000)] public string Note { get; set; } = "";
}

public class AppraisalContributionInput : AppraisalCommand
{
	[Required, StringLength(2000)] public string Strengths { get; set; } = "";
	[Required, StringLength(2000)] public string Suggestions { get; set; } = "";
}

public class AppraisalFollowUpInput : AppraisalCommand
{
	[Required, StringLength(2000)] public string Note { get; set; } = "";
	[Required] public bool? Completed { get; set; }
	public DateOnly? NextDate { get; set; }
}

public class AppraisalReviewInput : AppraisalCommand
{
	public AppraisalImprovementPlan? ImprovementPlan { get; set; }
	[Required, MinLength(1), MaxLength(20)] public AppraisalRating[] Ratings { get; set; } = [];
	[Required, StringLength(2000)] public string Feedback { get; set; } = "";
	[Required, StringLength(2000)] public string DevelopmentPlan { get; set; } = "";
}

public class AppraisalResponseInput : AppraisalCommand
{
	[Required] public bool? Dispute { get; set; }
	[StringLength(2000)] public string? Response { get; set; }
}

public class AppraisalResolutionInput : AppraisalCommand
{
	[Required, StringLength(2000)] public string Resolution { get; set; } = "";
	[MaxLength(20)] public AppraisalRating[]? Ratings { get; set; }
}

public class AppraisalSummaryDto
{
	public Guid Id { get; set; }
	public Guid CycleId { get; set; }
	public string CycleName { get; set; } = "";
	public Guid EmployeeId { get; set; }
	public Guid ReviewerId { get; set; }
	public string EmployeeName { get; set; } = "";
	public string ReviewerName { get; set; } = "";
	public DateOnly StartsOn { get; set; }
	public DateOnly EndsOn { get; set; }
	public string Status { get; set; } = "";
	public int Revision { get; set; }
	public int ApprovalLevels { get; set; }
	public int ApprovalsCompleted { get; set; }
	public bool IsHistorical { get; set; }
	public bool CanAddAssignments { get; set; }
	public bool CanApprove { get; set; }
	public bool CanContribute { get; set; }
	public bool CanFollowUp { get; set; }
	public bool CanReflect { get; set; }
	public bool CanReview { get; set; }
	public bool CanPublish { get; set; }
	public bool CanRespond { get; set; }
	public bool CanResolve { get; set; }
	public bool CanReassign { get; set; }
}

public class AppraisalDetailDto : AppraisalSummaryDto
{
	public AppraisalCriterion[] Criteria { get; set; } = [];
	public bool IsContributorOnly { get; set; }
	public int InvitedCount { get; set; }
	public AppraisalContribution[] Contributions { get; set; } = [];
	public AppraisalApproval[] Approvals { get; set; } = [];
	public AppraisalImprovementPlan? ImprovementPlan { get; set; }
	public AppraisalFollowUp[] FollowUps { get; set; } = [];
	public string? Reflection { get; set; }
	public AppraisalRating[]? Ratings { get; set; }
	public AppraisalRating[]? OriginalRatings { get; set; }
	public string? Feedback { get; set; }
	public string? DevelopmentPlan { get; set; }
	public decimal? WeightedScore { get; set; }
	public string? Response { get; set; }
	public string? Resolution { get; set; }
	public AppraisalHistoryDto[] History { get; set; } = [];
}

public partial interface IAppraisalAppService : IApplicationService
{
	Task<IReadOnlyList<AppraisalYearDto>> GetYearsAsync();
	Task<PagedResultDto<AppraisalStaffDto>> GetStaffAsync(AppraisalStaffListInput input);
	Task<AppraisalResultDto> LaunchAsync(AppraisalCycleInput input);
	Task<AppraisalResultDto> AddAssignmentsAsync(Guid id, AppraisalAssignmentsInput input);
	Task<PagedResultDto<AppraisalSummaryDto>> GetReviewsAsync(AppraisalReviewListInput input);
	Task<AppraisalDetailDto> GetReviewAsync(Guid id);
	Task<AppraisalResultDto> ReassignAsync(Guid id, AppraisalReassignmentInput input);
	Task<AppraisalResultDto> ReflectAsync(Guid id, AppraisalReflectionInput input);
	Task<AppraisalResultDto> ReviewAsync(Guid id, AppraisalReviewInput input);
	Task<AppraisalResultDto> ApproveAsync(Guid id, AppraisalApprovalInput input);
	Task<AppraisalResultDto> ContributeAsync(Guid id, AppraisalContributionInput input);
	Task<AppraisalResultDto> FollowUpAsync(Guid id, AppraisalFollowUpInput input);
	Task<AppraisalResultDto> PublishAsync(Guid id, AppraisalCommand input);
	Task<AppraisalResultDto> RespondAsync(Guid id, AppraisalResponseInput input);
	Task<AppraisalResultDto> ResolveAsync(Guid id, AppraisalResolutionInput input);
}
