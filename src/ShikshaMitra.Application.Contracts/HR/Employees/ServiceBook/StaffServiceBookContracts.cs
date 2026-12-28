using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Threading.Tasks;
using ShikshaMitra.Common;

namespace ShikshaMitra.HR.Employees;

public sealed class RecordStaffServiceEventRequest
{
	public Guid RequestId { get; set; }
	public StaffServiceEventType Type { get; set; }
	public DateOnly? EffectiveDate { get; set; }
	public DateOnly? DecisionDate { get; set; }
	public DateOnly? ProbationEndDate { get; set; }
	public DateOnly? HistoricalPeriodStart { get; set; }
	public bool Historical { get; set; }
	public DateOnly? JoiningDate { get; set; }
	[StringLength(80)] public string? EmploymentBasis { get; set; }
	[StringLength(160)] public string? RoleOrPosting { get; set; }
	[Range(0, 3650)] public int? NoticeDays { get; set; }
	[Required, StringLength(160)] public string Authority { get; set; } = string.Empty;
	[Required, StringLength(1000)] public string Summary { get; set; } = string.Empty;
	[StringLength(240)] public string? PaperReference { get; set; }
	public Guid? DocumentId { get; set; }
	public Guid? DocumentVersionId { get; set; }
	public Guid? CorrectsEntryId { get; set; }
	[StringLength(240)] public string? CorrectionReason { get; set; }
}

public sealed record StaffServiceEventDto(Guid Id, StaffServiceEventType Type, DateOnly? EffectiveDate,
	DateOnly? DecisionDate, DateOnly? ProbationEndDate, DateOnly? HistoricalPeriodStart, bool Historical,
	string Authority, string Summary, string? PaperReference, Guid? DocumentVersionId, Guid? CorrectsEntryId,
	string? CorrectionReason, Guid RecordedBy, DateTime RecordedAt, bool Superseded,
	string? EvidenceFileName, bool EvidenceUnavailable, DateOnly? JoiningDate, string? EmploymentBasis,
	string? RoleOrPosting, int? NoticeDays);

public sealed record StaffServiceBookDto(string EmployeeName, string StaffCode, string? StaffStatus,
	DateOnly? StatusEffectiveDate, DateOnly? ProbationDueDate, DateOnly? LastWorkingDay, DateOnly Today,
	IReadOnlyList<StaffServiceEventDto> Entries, bool HasMore, bool IsRehire, bool AwaitingRehireApproval);

public sealed record StaffDocumentVersionDto(Guid Id, string FileName, DateTime RecordedAt, bool Current);
public sealed record StaffServiceDocumentDto(Guid DocumentId, string FileName);

public sealed record StaffServiceBookClearanceDto(string LoanStatus, int? OutstandingLoans, int? OutstandingCustody,
	bool EquipmentReviewed, bool SettlementReviewed);
public sealed record StaffProbationDueRow(Guid EmployeeId, string EmployeeName, string StaffCode, DateOnly DueDate);
public sealed record StaffProbationDuePage(DateOnly Today, IReadOnlyList<StaffProbationDueRow> Items, bool HasMore);

public interface IStaffServiceBookAppService
{
	Task<StaffServiceBookDto> GetBookAsync(Guid employeeId, int offset = 0);
	Task<StaffServiceEventDto> RecordAsync(Guid employeeId, RecordStaffServiceEventRequest input);
	Task<IReadOnlyList<StaffDocumentVersionDto>> GetVersionsAsync(Guid employeeId, Guid documentId);
	Task<IReadOnlyList<StaffServiceDocumentDto>> GetDocumentsAsync(Guid employeeId);
	Task<DocumentDto> DownloadEvidenceAsync(Guid employeeId, Guid versionId);
	Task<StaffServiceBookClearanceDto> GetClearanceAsync(Guid employeeId);
	Task<byte[]> GetInspectionAsync(Guid employeeId, int offset);
	Task<StaffProbationDuePage> GetProbationDueAsync(int offset);
}
