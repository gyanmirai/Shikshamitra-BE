using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Threading.Tasks;
using System.Text.Json.Serialization;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.Payroll.RunPayroll;
using Volo.Abp.Application.Services;
using Volo.Abp.Auditing;

namespace ShikshaMitra.HR.Payroll.SalarySlips;

public record PayslipCorrectionDto(Guid Id, Guid SourceDocumentId, string Reason, string Status,
	string ConcurrencyStamp, RunPayrollItem? Candidate, Guid? ReviewedBy, DateTime? ReviewedAt,
	Guid? ResultDocumentId, string? SettlementMonth)
{
	public string SourceMonth { get; init; } = string.Empty;
	public int? AttendanceEvidenceVersion { get; init; }
	public List<PayslipCorrectionAttendanceDto> Attendance { get; init; } = [];
	/// <summary>One-off lines this correction proposes, and the issued lines it is compared with.</summary>
	public List<PayrollAdjustmentDto> Adjustments { get; init; } = [];
	public List<PayrollAdjustmentDto> OriginalAdjustments { get; init; } = [];
	public List<PayslipCorrectionAmountDto> OriginalEarningComponents { get; init; } = [];
	public List<PayslipCorrectionAmountDto> OriginalDeductionComponents { get; init; } = [];
	public decimal OriginalEarnings { get; init; }
	public decimal OriginalDeductions { get; init; }
	public decimal OriginalNetPay { get; init; }
	public decimal OriginalEmployerCost { get; init; }
	/// <summary>Describes an active correction for the current user. It is not part of saved command receipts.</summary>
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public PayslipCorrectionApprovalDto? Approval { get; init; }
}

public record PayslipCorrectionAmountDto(string Name, decimal Amount);

/// <param name="Required">The school requires payroll approval.</param>
/// <param name="CanComplete">The current user may reissue or settle this reviewed correction.</param>
/// <param name="BlockedCode">Error returned if the current user tries to complete it.</param>
public record PayslipCorrectionApprovalDto(bool Required, string? ApproverName, bool CanComplete, string? BlockedCode);

public class StartPayslipCorrectionDto
{
	public Guid DocumentId { get; set; }
	public Guid IdempotencyKey { get; set; }
	[Required, StringLength(1000)] public string Reason { get; set; } = string.Empty;
}

public class PayslipCorrectionActionDto
{
	[Required] public string ConcurrencyStamp { get; set; } = string.Empty;
}

public class PayslipCorrectionAttendanceDto
{
	public DateOnly Date { get; set; }
	public EmployeeAttendanceStatusType Status { get; set; }
	public bool? RecordPresent { get; set; }
	public DateTimeOffset? TimeIn { get; set; }
	public DateTimeOffset? TimeOut { get; set; }
	public string? SchoolLocalTimeIn { get; set; }
	public string? SchoolLocalTimeOut { get; set; }
	public bool RequiresExplicitPunchEdit { get; set; }
	public bool AttendanceReadOnly { get; set; }
	public bool CanRestoreOriginalPunches { get; set; }
	public bool HasApprovedHalfDay { get; set; }
	public decimal? ApprovedPaidUnits { get; set; }
	public decimal? ApprovedUnpaidUnits { get; set; }
	public bool CanEditPunches { get; set; }
	public bool? CanReplacePunches { get; set; }
}

public class PayslipCorrectionAttendanceEditDto
{
	private EmployeeAttendanceStatusType? status;
	private DateTimeOffset? timeIn;
	private DateTimeOffset? timeOut;
	private AttendancePunchEditDto? inPunchEdit;
	private AttendancePunchEditDto? outPunchEdit;
	public DateOnly Date { get; set; }
	public EmployeeAttendanceStatusType? Status { get => status; set { status = value; HasStatus = true; } }
	public bool? RecordPresent { get; set; }
	public DateTimeOffset? TimeIn { get => timeIn; set { timeIn = value; HasLegacyPunch = true; } }
	public DateTimeOffset? TimeOut { get => timeOut; set { timeOut = value; HasLegacyPunch = true; } }
	public AttendancePunchEditDto? InPunchEdit { get => inPunchEdit; set { inPunchEdit = value; HasPunchEdit = true; } }
	public AttendancePunchEditDto? OutPunchEdit { get => outPunchEdit; set { outPunchEdit = value; HasPunchEdit = true; } }
	[JsonIgnore] public bool HasLegacyPunch { get; private set; }
	[JsonIgnore] public bool HasPunchEdit { get; private set; }
	[JsonIgnore] public bool HasStatus { get; private set; }
}

public class CalculatePayslipCorrectionDto : PayslipCorrectionActionDto
{
	[Required] public List<PayslipCorrectionAttendanceDto> Attendance { get; set; } = [];
	public List<PayslipCorrectionAttendanceEditDto>? AttendanceEdits { get; set; }
	/// <summary>All editable one-off lines after the correction. Omit to keep the current lines.</summary>
	public List<PayslipCorrectionLineDto>? Adjustments { get; set; }
}

public class PayslipCorrectionLineDto
{
	/// <summary>Empty for a new line.</summary>
	public Guid? Id { get; set; }
	public Guid? EarningComponentId { get; set; }
	[Required, StringLength(100)] public string Name { get; set; } = string.Empty;
	public decimal Amount { get; set; }
	public bool IsEarning { get; set; }
	[Required, StringLength(500)] public string Reason { get; set; } = string.Empty;
	[StringLength(1000)] public string? Description { get; set; }
	[DisableAuditing] public SalaryTdsInput? SalaryTds { get; set; }
	public bool IsManualSalaryTds { get; set; }
}

public class SettlePayslipCorrectionDto : PayslipCorrectionActionDto
{
	[Required] public string TargetMonth { get; set; } = string.Empty;
	public Guid PreviewRunId { get; set; }
}

public interface IPayslipCorrectionAppService : IApplicationService
{
	Task<List<PayslipCorrectionDto>> GetAsync(Guid documentId);
	Task<PayslipCorrectionDto> StartAsync(StartPayslipCorrectionDto input);
	Task<PayslipCorrectionDto> CalculateAsync(Guid id, CalculatePayslipCorrectionDto input);
	Task<PayslipCorrectionDto> ReviewAsync(Guid id, PayslipCorrectionActionDto input);
	Task<PayslipCorrectionDto> CancelAsync(Guid id, PayslipCorrectionActionDto input);
	Task<PayslipCorrectionDto> ApplyAsync(Guid id, PayslipCorrectionActionDto input);
	Task<PayslipCorrectionDto> SettleAsync(Guid id, SettlePayslipCorrectionDto input);
}
