using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Threading.Tasks;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.Communication;

public sealed class FamilySuggestionInput
{
	public Guid? StudentId { get; set; }
	[Required, MaxLength(10)] public string Scope { get; set; } = string.Empty;
	[Required, MaxLength(200)] public string Title { get; set; } = string.Empty;
	[Required, MaxLength(4000)] public string Description { get; set; } = string.Empty;
	[Required, MaxLength(10)] public string Visibility { get; set; } = string.Empty;
	public Guid? RequestId { get; set; }
}

public sealed record FamilySuggestionDto(Guid Id, string Title, string Description, string Scope,
	string Visibility, DateTimeOffset CreatedAt, Guid? StandardId, Guid? DivisionId, string? SenderName = null,
	string? Feedback = null);

public sealed class FamilySuggestionQueueInput
{
	public Guid? BoardId { get; set; }
	public Guid? MediumId { get; set; }
	public Guid? ClassId { get; set; }
	public Guid? DivisionId { get; set; }
	public string? Scope { get; set; }
	public string? Search { get; set; }
	public DateTimeOffset? CreatedFrom { get; set; }
	public DateTimeOffset? CreatedTo { get; set; }
	public bool? HasFeedback { get; set; }
	public bool IncludeItems { get; set; } = true;
	public int SkipCount { get; set; }
	public int MaxResultCount { get; set; } = 100;
}

public sealed class FamilySuggestionFeedbackInput
{
	[Required, MaxLength(4000)] public string Feedback { get; set; } = string.Empty;
}

public sealed class FamilyAppointmentInput
{
	[Required] public Guid StudentId { get; set; }
	[Required] public Guid TeacherId { get; set; }
	[Required, MaxLength(2000)] public string Reason { get; set; } = string.Empty;
	[Required] public DateTimeOffset StartAt { get; set; }
	[Range(1, 120)] public int DurationMinutes { get; set; }
	public Guid? RequestId { get; set; }
}

public sealed class FamilyAppointmentDecisionInput
{
	[Required, MaxLength(10)] public string Decision { get; set; } = string.Empty;
	[MaxLength(1000)] public string? DeclineReason { get; set; }
}

public sealed class AppointmentWorklistInput
{
	public Guid? BoardId { get; set; }
	public Guid? MediumId { get; set; }
	public Guid? ClassId { get; set; }
	public Guid? DivisionId { get; set; }
	public string Status { get; set; } = "Pending";
	public string? Search { get; set; }
	public DateTimeOffset? CreatedFrom { get; set; }
	public DateTimeOffset? CreatedTo { get; set; }
	public DateTimeOffset? StartFrom { get; set; }
	public DateTimeOffset? StartTo { get; set; }
	public bool IncludeItems { get; set; } = true;
	public int SkipCount { get; set; }
	public int MaxResultCount { get; set; } = 10;
}

public sealed record AppointmentWorklistRow(Guid Id, string StudentName, string TeacherName, string Reason,
	DateTimeOffset StartAt, int DurationMinutes, string Status, string? Note, DateTimeOffset CreatedAt);
public sealed record AppointmentWorklist(List<AppointmentWorklistRow> Items, long TotalCount, Dictionary<string, long> Counts);
public sealed class AppointmentStaffDecisionInput
{
	[Required, MaxLength(10)] public string Decision { get; set; } = string.Empty;
	[MaxLength(1000)] public string? Note { get; set; }
}

public sealed record AppointmentTeacherDto(Guid Id, string Name, string Role, List<string> SubjectNames);
public sealed record FamilyAppointmentDto(Guid Id, Guid StudentId, Guid TeacherId, string TeacherName,
	string Reason, DateTimeOffset StartAt, int DurationMinutes, string Status, string? DeclineReason,
	DateTimeOffset CreatedAt);

public interface IFamilySuggestionAppService : IApplicationService
{
	Task<FamilySuggestionDto> CreateAsync(FamilySuggestionInput input);
	Task<PagedResultDto<FamilySuggestionDto>> GetMineAsync(int skipCount, int maxResultCount);
	Task<FamilySuggestionDto> GetMineAsync(Guid id);
	Task<PagedResultDto<FamilySuggestionDto>> GetQueueAsync(FamilySuggestionQueueInput input);
	Task<FamilySuggestionDto> SendFeedbackAsync(Guid id, FamilySuggestionFeedbackInput input);
	Task<FamilySuggestionDto> GetQueueAsync(Guid id);
}

public interface IFamilyAppointmentAppService : IApplicationService
{
	Task<List<AppointmentTeacherDto>> GetTeachersAsync(Guid studentId);
	Task<FamilyAppointmentDto> CreateAsync(FamilyAppointmentInput input);
	Task<PagedResultDto<FamilyAppointmentDto>> GetMineAsync(int skipCount, int maxResultCount);
	Task<FamilyAppointmentDto> GetMineAsync(Guid id);
	Task<FamilyAppointmentDto> CancelAsync(Guid id);
	Task<PagedResultDto<FamilyAppointmentDto>> GetAssignedAsync(int skipCount, int maxResultCount);
	Task<FamilyAppointmentDto> GetAssignedAsync(Guid id);
	Task<FamilyAppointmentDto> DecideAsync(Guid id, FamilyAppointmentDecisionInput input);
	Task<AppointmentWorklist> GetWorklistAsync(AppointmentWorklistInput input);
	Task<FamilyAppointmentDto> DecideStaffAsync(Guid id, AppointmentStaffDecisionInput input);
}
