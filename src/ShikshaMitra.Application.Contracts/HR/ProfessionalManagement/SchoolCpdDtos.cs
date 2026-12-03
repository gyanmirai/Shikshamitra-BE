using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Threading.Tasks;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.HR.ProfessionalManagement;

public record SchoolCpdAccess(bool Own, bool Setup, bool Record, bool Review, bool Report);
public record SchoolCpdBoard(Guid Id, Guid AcademicYearId, string Label, bool IsCbse);
public record SchoolCpdPeriodDto(Guid Id, Guid BoardId, string BoardName, DateOnly StartsOn, DateOnly EndsOn,
	string PolicyReference, bool IsCbse, bool AcceptSignedRoster, bool AllowOwnClaims);
public record SchoolCpdEmployee(Guid Id, string Name, string Code);
public record SchoolCpdParticipantDto(Guid Id, int Revision, Guid EmployeeId, string Name, string Code, DateOnly StartsOn, DateOnly EndsOn);
public record SchoolCpdPopulationOutcome(string Code, string Status);
public record SchoolCpdProgress(Guid Id, string Name, string Code, int CreditedMinutes, int BoardMinutes,
	int SchoolMinutes, int OpenItems);
public record SchoolCpdRosterResult(Guid? SessionId, IReadOnlyList<SchoolCpdRosterOutcome> Rows);
public record SchoolCpdRosterOutcome(Guid EmployeeId, Guid PeriodId, string Status, Guid? ClaimId);
public record SchoolCpdRecordDto(Guid Id, int Revision, Guid EmployeeId, Guid? PeriodId, string Name, string Activity,
	string Provider, string SessionReference, DateOnly CompletedOn, TeacherCpdKind Kind, TeacherCpdMode Mode,
	int? ClaimedMinutes, TeacherCpdStatus Status, int? VerifiedMinutes, int CreditedMinutes, TeacherCpdChannel? Channel,
	TeacherCpdDomain? Domain, bool? SubjectSpecific, string ClassificationReference, string? EvidenceReference,
	string? Note, bool CanReview, bool DutyNominee, string? NominationReference, DateTimeOffset? DutyStartsAt,
	DateTimeOffset? DutyEndsAt, Guid? DecisionId, bool CanCorrect, SchoolCpdEntryOrigin EntryOrigin, bool RosterAttestation,
	string? DecisionPolicyReference);

public class SchoolCpdPeriodInput
{
	public Guid BoardId { get; set; }
	public DateOnly StartsOn { get; set; }
	public DateOnly EndsOn { get; set; }
	[Required, StringLength(160)] public string PolicyReference { get; set; } = "";
	public bool AcceptSignedRoster { get; set; }
	public bool AllowOwnClaims { get; set; }
}

public class SchoolCpdParticipantInput
{
	public Guid EmployeeId { get; set; }
	public DateOnly StartsOn { get; set; }
	public DateOnly EndsOn { get; set; }
}

public class SchoolCpdPopulationInput
{
	[MinLength(1), MaxLength(250)] public List<string> Codes { get; set; } = [];
	public DateOnly StartsOn { get; set; }
	public DateOnly EndsOn { get; set; }
}

public class SchoolCpdParticipantDatesInput
{
	public int ExpectedRevision { get; set; }
	public DateOnly StartsOn { get; set; }
	public DateOnly EndsOn { get; set; }
}

public class SchoolCpdActivityInput
{
	[Required, StringLength(160)] public string Activity { get; set; } = "";
	[Required, StringLength(160)] public string Provider { get; set; } = "";
	[StringLength(160)] public string? SessionReference { get; set; }
	public DateOnly CompletedOn { get; set; }
	public TeacherCpdKind Kind { get; set; }
	public TeacherCpdMode Mode { get; set; }
	public int? Minutes { get; set; }
	[StringLength(160)] public string? EvidenceReference { get; set; }
}

public class SchoolCpdRosterInput : SchoolCpdActivityInput
{
	public Guid RequestId { get; set; }
	public bool SchoolRun { get; set; }
	[StringLength(160)] public string? NominationReference { get; set; }
	public DateTimeOffset? DutyStartsAt { get; set; }
	public DateTimeOffset? DutyEndsAt { get; set; }
	[MinLength(1), MaxLength(250)] public List<SchoolCpdAttendeeInput> Attendees { get; set; } = [];
}

public class SchoolCpdAttendeeInput
{
	public Guid EmployeeId { get; set; }
	public Guid PeriodId { get; set; }
	public bool RosterEvidenceCoversAttendee { get; set; }
	public bool DutyNominee { get; set; }
	public TeacherCpdDomain? Domain { get; set; }
	public bool? SubjectSpecific { get; set; }
	public int? ActualMinutes { get; set; }
	public bool ConfirmDistinctEvent { get; set; }
	[StringLength(160)] public string? ClassificationReference { get; set; }
}

public class SchoolCpdOwnClaimInput : SchoolCpdActivityInput
{
	public Guid RequestId { get; set; }
	public Guid PeriodId { get; set; }
	public int ExpectedRevision { get; set; }
}

public class SchoolCpdReviewInput : TeacherCpdDecisionInput
{
	public bool? SubjectSpecific { get; set; }
	[StringLength(160)] public string? ClassificationReference { get; set; }
}

public class SchoolCpdReconcileInput
{
	public Guid PeriodId { get; set; }
	public int ExpectedRevision { get; set; }
}

public class SchoolCpdCorrectionInput : TeacherPilotCommand
{
	[Required, StringLength(160)] public string EvidenceReference { get; set; } = "";
}

public interface ISchoolCpdAppService : IApplicationService
{
	Task<SchoolCpdAccess> GetAccessAsync();
	Task<List<SchoolCpdBoard>> GetBoardsAsync();
	Task<List<SchoolCpdPeriodDto>> GetPeriodsAsync(bool own);
	Task<SchoolCpdPeriodDto> CreatePeriodAsync(SchoolCpdPeriodInput input);
	Task<List<SchoolCpdEmployee>> FindEmployeesAsync(string? search);
	Task<List<SchoolCpdParticipantDto>> GetParticipantsAsync(Guid periodId);
	Task<List<SchoolCpdProgress>> GetProgressAsync(Guid periodId);
	Task AddParticipantAsync(Guid periodId, SchoolCpdParticipantInput input);
	Task<List<SchoolCpdPopulationOutcome>> AddPopulationAsync(Guid periodId, SchoolCpdPopulationInput input);
	Task UpdateParticipantDatesAsync(Guid periodId, Guid participantId, SchoolCpdParticipantDatesInput input);
	Task<SchoolCpdRosterResult> PreviewRosterAsync(SchoolCpdRosterInput input);
	Task<SchoolCpdRosterResult> RecordRosterAsync(SchoolCpdRosterInput input);
	Task<PagedResultDto<SchoolCpdRecordDto>> GetRecordsAsync(Guid? periodId, bool own, bool unassigned, PagedResultRequestDto input);
	Task<Guid> SubmitOwnAsync(Guid? id, SchoolCpdOwnClaimInput input);
	Task ReviewAsync(Guid id, SchoolCpdReviewInput input);
	Task CorrectRecordedEvidenceAsync(Guid id, SchoolCpdCorrectionInput input);
	Task ReconcileAsync(Guid id, SchoolCpdReconcileInput input);
	Task<byte[]> ExportAsync(Guid periodId);
}
