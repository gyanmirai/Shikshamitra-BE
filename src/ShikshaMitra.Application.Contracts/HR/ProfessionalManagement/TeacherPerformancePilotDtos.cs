using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Threading.Tasks;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.HR.ProfessionalManagement;

public enum TeacherGrowthOperation { Propose, Agree, DraftObservation, ShareObservation, TeacherContext, Handover, FollowUp, Complete, Defer }

public record TeacherPilotContextDto(bool Paused, bool Coaching, bool Cpd, string? CohortName, bool OwnEnrollmentActive,
	bool CanStart, bool SchoolCpd, DateOnly? StartsOn, DateOnly? EndsOn);
public record TeacherPilotYearDto(Guid Id, string Name);
public record TeacherPilotEmployeeDto(Guid Id, Guid UserId, string Name, string Code);
public record TeacherPilotCohortDto(Guid Id, int Revision, Guid AcademicYearId, string Name, DateOnly StartsOn,
	DateOnly EndsOn, DateOnly CpdStartsOn, DateOnly CpdEndsOn, string GoalPrompt, string GujaratiPrompt,
	string WorksheetReference, Guid? WorksheetOfficerUserId);
public record TeacherPilotMemberDto(Guid Id, int Revision, Guid TeacherEmployeeId, string TeacherName,
	Guid? MentorEmployeeId, string MentorName, bool Closed);
public record TeacherPilotGrowthDto(Guid MemberId, string TeacherName, int Revision, int MentorRevision, bool IsTeacher, bool Closed, TeacherGoalStatus? Status,
	string GoalPrompt, string GujaratiPrompt, string? Goal, string? Action, string? Support, DateOnly? DueOn,
	string? ObservationContext, string? Strength, string? NextAction, DateOnly? FollowUpDueOn, bool ObservationShared,
	string? TeacherContext, string? Handover, bool NeedsHandover, DateOnly? FollowedUpOn, string? FollowUp, string? ClosureReason, bool SelfDirected);
public record TeacherCpdClaimDto(Guid Id, int Revision, Guid MemberId, string TeacherName, string Activity, string Provider,
	string SessionReference, DateOnly CompletedOn, TeacherCpdKind Kind, TeacherCpdMode Mode, int? ClaimedAttendanceMinutes,
	TeacherCpdStatus Status, int? VerifiedAttendanceMinutes, int CreditedMinutes, TeacherCpdChannel? Channel,
	TeacherCpdDomain? Domain, string? ProfileReference, string? Note, string? EvidenceReference, bool CanDecide);
public record TeacherCpdCreditDto(TeacherCpdChannel Channel, TeacherCpdDomain Domain, TeacherCpdMode Mode, int Minutes);
public record TeacherCpdWorksheetDto(string Reference, DateOnly StartsOn, DateOnly EndsOn, DateTimeOffset AsOf,
	int StaffCount, int VerifiedClaimCount, IReadOnlyList<TeacherCpdCreditDto> Totals);
public record TeacherPilotCommandResult(Guid Id, int AppliedRevision, bool Replayed);

public class TeacherPilotPageInput
{
	[Range(0, 100000)] public int SkipCount { get; set; }
	[Range(1, 100)] public int MaxResultCount { get; set; } = 25;
}

public class TeacherPilotCommand
{
	public Guid RequestId { get; set; }
	[Range(0, int.MaxValue)] public int ExpectedRevision { get; set; }
}

public class TeacherPilotCohortInput : TeacherPilotCommand
{
	public Guid AcademicYearId { get; set; }
	[Required, StringLength(160)] public string Name { get; set; } = "";
	public DateOnly StartsOn { get; set; }
	public DateOnly EndsOn { get; set; }
	public DateOnly CpdStartsOn { get; set; }
	public DateOnly CpdEndsOn { get; set; }
	[StringLength(500)] public string? GoalPrompt { get; set; }
	[StringLength(500)] public string? GujaratiPrompt { get; set; }
	[StringLength(160)] public string? WorksheetReference { get; set; }
	public Guid? WorksheetOfficerUserId { get; set; }
}

public class TeacherPilotMemberInput : TeacherPilotCommand
{
	public Guid TeacherEmployeeId { get; set; }
	public Guid MentorEmployeeId { get; set; }
}

public class TeacherPilotReassignInput : TeacherPilotCommand
{
	public Guid MentorEmployeeId { get; set; }
	[Required, StringLength(500)] public string Reason { get; set; } = "";
}

public class TeacherGrowthInput : TeacherPilotCommand
{
	[EnumDataType(typeof(TeacherGrowthOperation))] public TeacherGrowthOperation Operation { get; set; }
	public int? MentorRevision { get; set; }
	[StringLength(2000)] public string? Text { get; set; }
	[StringLength(2000)] public string? Action { get; set; }
	[StringLength(2000)] public string? Support { get; set; }
	public DateOnly? Date { get; set; }
}

public class TeacherCpdClaimInput : TeacherPilotCommand
{
	[Required, StringLength(160)] public string Activity { get; set; } = "";
	[Required, StringLength(160)] public string Provider { get; set; } = "";
	[StringLength(160)] public string? SessionReference { get; set; }
	public DateOnly CompletedOn { get; set; }
	[EnumDataType(typeof(TeacherCpdKind))] public TeacherCpdKind Kind { get; set; }
	[EnumDataType(typeof(TeacherCpdMode))] public TeacherCpdMode Mode { get; set; }
	public int? ClaimedAttendanceMinutes { get; set; }
}

public class TeacherCpdDecisionInput : TeacherPilotCommand
{
	[EnumDataType(typeof(TeacherCpdStatus))] public TeacherCpdStatus Decision { get; set; }
	public int? VerifiedAttendanceMinutes { get; set; }
	public int CreditedMinutes { get; set; }
	public TeacherCpdChannel? Channel { get; set; }
	public TeacherCpdDomain? Domain { get; set; }
	[Required, StringLength(2000)] public string Note { get; set; } = "";
	[StringLength(160)] public string? EvidenceReference { get; set; }
}

public interface ITeacherPerformancePilotAppService : IApplicationService
{
	Task<TeacherPilotContextDto> GetContextAsync();
	Task<TeacherPilotCommandResult> StartAsync(TeacherPilotCommand input);
	Task<TeacherPilotCohortDto?> GetCohortAsync();
	Task<IReadOnlyList<TeacherPilotYearDto>> GetYearsAsync();
	Task<PagedResultDto<TeacherPilotEmployeeDto>> GetEmployeeOptionsAsync(Guid academicYearId, string? search, TeacherPilotPageInput page);
	Task<PagedResultDto<TeacherPilotMemberDto>> GetMembersAsync(TeacherPilotPageInput page);
	Task<TeacherPilotCommandResult> SaveCohortAsync(TeacherPilotCohortInput input);
	Task<TeacherPilotCommandResult> EnrollAsync(TeacherPilotMemberInput input);
	Task<TeacherPilotCommandResult> ReassignAsync(Guid memberId, TeacherPilotReassignInput input);
	Task<TeacherPilotCommandResult> CloseMemberAsync(Guid memberId, TeacherPilotCommand input);
	Task<PagedResultDto<TeacherPilotGrowthDto>> GetGrowthAsync(TeacherPilotPageInput page);
	Task<TeacherPilotCommandResult> ChangeGrowthAsync(Guid memberId, TeacherGrowthInput input);
	Task<PagedResultDto<TeacherCpdClaimDto>> GetClaimsAsync(bool verify, TeacherPilotPageInput page);
	Task<TeacherPilotCommandResult> CreateClaimAsync(TeacherCpdClaimInput input);
	Task<TeacherPilotCommandResult> SaveClaimAsync(Guid id, TeacherCpdClaimInput input);
	Task<TeacherPilotCommandResult> SubmitClaimAsync(Guid id, TeacherPilotCommand input);
	Task<TeacherPilotCommandResult> DecideClaimAsync(Guid id, TeacherCpdDecisionInput input);
	Task<TeacherCpdWorksheetDto> GetWorksheetAsync();
}
