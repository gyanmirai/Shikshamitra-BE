using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Threading.Tasks;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

public record PayrollApprovalSettingsDto(string Mode, int Version, Guid? ApproverId, bool AllowSelfFinalization,
	IReadOnlyList<PayrollSectionRouteDto> SectionRoutes, Guid? AlternateApproverId = null, bool Paused = false,
	string? ApproverName = null, string? AlternateApproverName = null, bool CanManage = false);
public record PayrollApproverDto(Guid Id, string Name);
public record PayrollSectionRouteDto(Guid StageId, Guid RoleId);
public record PayrollSectionOptionDto(Guid Id, string Name)
{
	public Guid? AcademicYearId { get; init; }
}
public record PayrollSectionOptionsDto(IReadOnlyList<PayrollSectionOptionDto> Stages, IReadOnlyList<PayrollSectionOptionDto> Roles);

public class PayrollApprovalSettingsCommand
{
	[Range(0, int.MaxValue)] public int ExpectedVersion { get; set; }
	[Required, StringLength(500)] public string Reason { get; set; } = "";
}

public class ConfigurePayrollApprovalCommand : PayrollApprovalSettingsCommand
{
	public Guid ApproverId { get; set; }
	public bool AllowSelfFinalization { get; set; }
}

public class ConfigurePayrollSectionsCommand : PayrollApprovalSettingsCommand
{
	[Required, MaxLength(1000)] public List<PayrollSectionRouteDto>? SectionRoutes { get; set; }
}

public class ConfigurePayrollWorkflowCommand : PayrollApprovalSettingsCommand
{
	[Required, StringLength(16)] public string Mode { get; set; } = "";
	public Guid? ApproverId { get; set; }
	public Guid? AlternateApproverId { get; set; }
	public bool AllowSelfFinalization { get; set; }
	[Required, MaxLength(1000)] public List<PayrollSectionRouteDto>? SectionRoutes { get; set; }
}

public record PayrollSectionAssignmentOptionDto(Guid EmployeeId, IReadOnlyList<PayrollSectionOptionDto> Stages);

public class PayrollSectionAssignmentInput : PayrollPreviewMonthInput
{
	[Required, MinLength(1), MaxLength(1000)] public List<Guid> EmployeeIds { get; set; } = [];
}

public class SubmitPayrollCommand : PayrollSectionAssignmentInput
{
	public Guid CommandKey { get; set; }
	public Guid PreviewRunId { get; set; }
	public Guid? PreviousSubmissionId { get; set; }
	public int ExpectedSettingsVersion { get; set; }
	public bool SelfFinalize { get; set; }
	[MaxLength(1000)] public Dictionary<Guid, Guid>? SectionAssignments { get; set; }
}

public class ResolvePayrollSubmissionCommand
{
	public Guid? BankAccountId { get; set; }
	public Guid CommandKey { get; set; }
	[Range(1, int.MaxValue)] public int ExpectedVersion { get; set; }
	[StringLength(500)] public string? Reason { get; set; }
	[MinLength(1), MaxLength(1000)] public Guid[]? EmployeeIds { get; set; }
}

public record PayrollSubmissionSummaryDto(int TotalCount, int PendingSections, int PendingApprovals, bool HasCorrections);

public record PayrollSubmissionDto(Guid Id, string Month, string State, int Version, int StaffCount,
	decimal NetPay, Guid SubmitterId, Guid ApproverId, bool SelfFinalization, DateTime SubmittedAt,
	DateTime? ResolvedAt, string? ReasonCode, bool IsStale, string[] AllowedActions,
	Guid? StageId = null, Guid? ReviewerRoleId = null, string? StageName = null, string? ReviewerRoleName = null,
	Guid? ResolvedByUserId = null, string? ResolutionReason = null, string? ResolvedByName = null,
	bool SalaryVisible = true, Guid? CycleId = null, Guid[]? ReturnedEmployeeIds = null);

public record PayrollSubmissionDetailDto(PayrollSubmissionDto Submission, List<RunPayrollItem> Items);

public class PayrollSubmissionPageInput : PayrollPreviewMonthInput
{
	[Range(0, 500000)] public int Offset { get; set; }
	[Range(1, 100)] public int Size { get; set; } = 25;
	public Guid? FocusId { get; set; }
	public Guid? CycleId { get; set; }
	public bool SectionsOnly { get; set; }
	public bool LatestOnly { get; set; }
}

public class PayrollSubmissionStaffInput
{
	[Range(0, 500000)] public int Offset { get; set; }
	[Range(1, 100)] public int Size { get; set; } = 25;
	[MaxLength(256)] public string? Search { get; set; }
	[RegularExpression("^(staff|payableDays|netPay)$")] public string Sort { get; set; } = "staff";
	public bool Descending { get; set; }
}

public record PayrollSubmissionPageDto(List<PayrollSubmissionDto> Items, int Offset,
	PayrollSubmissionSummaryDto Summary, Guid? RecommendedId);

public record PayrollSubmissionStaffPageDto(PayrollSubmissionDto Submission, List<RunPayrollItem> Items, int TotalCount);

public record PayrollReturnStaffDto(Guid EmployeeId, string EmployeeName, string EmployeeIdentifier,
	Guid? ReviewSectionId, string? ReviewSectionName);

public record PayrollReturnBatchDto(Guid Id, int Version, int StaffCount, string State, bool IsStale, string[] AllowedActions);

public record PayrollReturnRosterDto(PayrollReturnBatchDto Submission, List<PayrollReturnStaffDto> Items, int TotalCount);

public interface IPayrollApprovalAppService : IApplicationService
{
	Task<PayrollApprovalSettingsDto> GetSettingsAsync();
	Task<List<PayrollApproverDto>> GetApproversAsync(string? search);
	Task<PayrollApprovalSettingsDto> ConfigureWorkflowAsync(ConfigurePayrollWorkflowCommand command);
	Task<PayrollApprovalSettingsDto> ConfigureAsync(ConfigurePayrollApprovalCommand command);
	Task<PayrollSectionOptionsDto> GetSectionOptionsAsync();
	Task<List<PayrollApproverDto>> GetSectionReviewersAsync(Guid stageId, Guid roleId);
	Task<PayrollApprovalSettingsDto> ConfigureSectionsAsync(ConfigurePayrollSectionsCommand command);
	Task<PayrollApprovalSettingsDto> ChangeModeAsync(string action, PayrollApprovalSettingsCommand command);
	Task<PayrollSubmissionSummaryDto> GetSummaryAsync(PayrollPreviewMonthInput input);
	Task<List<PayrollSubmissionDto>> GetListAsync(PayrollPreviewMonthInput input);
	Task<PayrollSubmissionPageDto> GetPageAsync(PayrollSubmissionPageInput input);
	Task<PayrollReturnRosterDto> GetReturnRosterAsync(Guid id, int version);
	Task<PayrollSubmissionStaffPageDto> GetStaffPageAsync(Guid id, PayrollSubmissionStaffInput input);
	Task<PayrollSubmissionDetailDto> GetAsync(Guid id);
	Task<List<PayrollUndecidedLeaveDto>> GetUndecidedLeaveAsync(Guid id);
	Task<List<PayrollSectionAssignmentOptionDto>> GetSectionAssignmentsAsync(PayrollSectionAssignmentInput input);
	Task<PayrollSubmissionDto> SubmitAsync(SubmitPayrollCommand command);
	Task<List<PayrollSubmissionDto>> SubmitSectionsAsync(SubmitPayrollCommand command);
	Task<PayrollSubmissionDto> ResolveAsync(Guid id, string action, ResolvePayrollSubmissionCommand command);
}
