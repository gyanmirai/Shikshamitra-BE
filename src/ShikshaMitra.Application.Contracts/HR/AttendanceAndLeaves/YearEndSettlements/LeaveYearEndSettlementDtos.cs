using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Threading.Tasks;
using FluentValidation;

namespace ShikshaMitra.HR.AttendanceAndLeaves.YearEndSettlements;

public class LeaveYearEndSettlementPreviewRequest
{
	public Guid AcademicYearId { get; set; }
}

public class LeaveYearEndSettlementPreviewRequestValidator : AbstractValidator<LeaveYearEndSettlementPreviewRequest>
{
	public LeaveYearEndSettlementPreviewRequestValidator()
	{
		RuleFor(x => x.AcademicYearId).NotEmpty();
	}
}

public class LeaveYearEndSettlementListRequest
{
	public Guid AcademicYearId { get; set; }
}

public class LeaveYearEndSettlementRowsRequest
{
	[RegularExpression("^(employeeName|amount|payrollMonth|carriedDays|encashedDays|forfeitedDays|unusedDays|accruedDays|carryInDays|approvedUsedDays|pendingDays|status)$")]
	public string? SortBy { get; set; }
	public bool Descending { get; set; }
	public bool BlockedOnly { get; set; }
}

public class LeaveYearEndSettlementPageRequest : LeaveYearEndSettlementRowsRequest
{
	[Required]
	public Guid AcademicYearId { get; set; }

	[Range(0, int.MaxValue)]
	public int SkipCount { get; set; }

	[Range(1, 100)]
	public int MaxResultCount { get; set; } = 25;
}

public class LeaveYearEndSettlementFinalizeRequest
{
	[Required]
	[RegularExpression("^[0-9A-F]{64}$")]
	public string ReviewToken { get; set; } = string.Empty;
}

public class LeaveYearEndSettlementRunDto
{
	public Guid Id { get; set; }
	public Guid AcademicYearId { get; set; }
	public Guid? TargetAcademicYearId { get; set; }
	public string Status { get; set; } = string.Empty;
	public bool? AwaitingYearEnd { get; set; }
	public bool? IncludesOwnPayout { get; set; }
	public DateTime PreviewedAt { get; set; }
	public DateTime? FinalizedAt { get; set; }
	public int TotalItems { get; set; }
	public int FinalizedItems { get; set; }
	public int BlockedItems { get; set; }
	public decimal TotalCarriedDays { get; set; }
	public decimal TotalEncashedDays { get; set; }
	public decimal TotalForfeitedDays { get; set; }
	public decimal TotalEncashmentAmount { get; set; }
	public string? ReviewToken { get; set; }
	public List<LeaveYearEndSettlementItemDto> Items { get; set; } = new();
}

public class LeaveYearEndSettlementItemDto
{
	public Guid Id { get; set; }
	public Guid RunId { get; set; }
	public Guid SourceAcademicYearId { get; set; }
	public Guid? TargetAcademicYearId { get; set; }
	public Guid EmployeeId { get; set; }
	public string EmployeeName { get; set; } = string.Empty;
	public string EmployeeCode { get; set; } = string.Empty;
	public Guid SourceLeavePolicyId { get; set; }
	public Guid SourceLeavePolicyRuleId { get; set; }
	public Guid? TargetLeavePolicyRuleId { get; set; }
	public decimal AccruedDays { get; set; }
	public decimal CarryInDays { get; set; }
	public decimal ApprovedUsedDays { get; set; }
	public decimal PendingDays { get; set; }
	public decimal UnusedDays { get; set; }
	public decimal CarriedDays { get; set; }
	public decimal EncashedDays { get; set; }
	public decimal ForfeitedDays { get; set; }
	public string? PayrollMonth { get; set; }
	public decimal Amount { get; set; }
	public string Status { get; set; } = string.Empty;
	public List<string> IssueCodes { get; set; } = new();
	public Guid? PayrollAdjustmentId { get; set; }
}

public interface ILeaveYearEndSettlementAppService
{
	Task<List<LeaveYearEndSettlementRunDto>> GetListAsync(LeaveYearEndSettlementListRequest input);
	Task<LeaveYearEndSettlementRunDto> GetAsync(Guid runId);
	Task<LeaveYearEndSettlementRunDto?> GetPageAsync(LeaveYearEndSettlementPageRequest input);
	Task<List<LeaveYearEndSettlementItemDto>> GetExportAsync(Guid runId, LeaveYearEndSettlementRowsRequest input);
	Task<LeaveYearEndSettlementRunDto> PreviewAsync(LeaveYearEndSettlementPreviewRequest input, bool summaryOnly = false);
	Task<LeaveYearEndSettlementRunDto> FinalizeAsync(Guid runId, LeaveYearEndSettlementFinalizeRequest input, bool summaryOnly = false);
}
