using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.Students.Records;

public class CreateStudentRecordChangeDto
{
	public Guid StudentId { get; set; }
	[Required, MaxLength(40)] public string Section { get; set; } = string.Empty;
	[Required, MaxLength(80)] public string ClientKey { get; set; } = string.Empty;
	[Required, MaxLength(2000)] public string Reason { get; set; } = string.Empty;
	[Required] public string ExpectedSnapshot { get; set; } = string.Empty;
	public JsonElement Payload { get; set; }
	public DateTimeOffset? EffectiveAt { get; set; }
	public Guid? CorrectsChangeId { get; set; }
}
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public class CreateStudentDivisionChangeDto
{
	[Required] public Guid? DivisionId { get; set; }
	[Required, MaxLength(80)] public string ClientKey { get; set; } = string.Empty;
	[Required, MaxLength(2000)] public string Reason { get; set; } = string.Empty;
	[Required] public string ExpectedSnapshot { get; set; } = string.Empty;
}
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public class CreateStudentRollNumberChangeDto
{
	public Guid AcademicYearId { get; set; }
	public Guid StandardId { get; set; }
	public Guid DivisionId { get; set; }
	public int? ExpectedRollNumber { get; set; }
	[Range(1, int.MaxValue)] public int RollNumber { get; set; }
	[Required, MaxLength(80)] public string ClientKey { get; set; } = string.Empty;
	[Required, MaxLength(2000)] public string Reason { get; set; } = string.Empty;
}
public class StudentDivisionChangeOptionsDto
{
	public Guid AcademicYearId { get; set; }
	public string StandardName { get; set; } = string.Empty;
	public Guid DivisionId { get; set; }
	public int? RollNumber { get; set; }
	public string Snapshot { get; set; } = string.Empty;
	public List<StudentDivisionChangeOptionDto> Divisions { get; set; } = [];
}
public sealed record StudentDivisionChangeOptionDto(Guid Id, string Name);
public class StudentRecordChangeQueryDto : PagedAndSortedResultRequestDto, IValidatableObject
{
	public bool ApprovableOnly { get; set; }
	public Guid? BoardId { get; set; }
	public Guid? MediumId { get; set; }
	public Guid? StandardId { get; set; }
	public Guid? DivisionId { get; set; }
	public Guid? StudentId { get; set; }
	public Guid? AcademicYearId { get; set; }
	[MaxLength(40)] public string? Section { get; set; }
	public string? Status { get; set; }
	public bool InProgressOnly { get; set; }
	public DateTimeOffset? CreatedFrom { get; set; }
	public DateTimeOffset? CreatedBefore { get; set; }

	public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
	{
		if (CreatedFrom >= CreatedBefore)
			yield return new ValidationResult("Created before must be later than created from.", [nameof(CreatedBefore)]);
	}
}
public class StudentRecordDecisionDto
{
	[Required, MaxLength(2000)] public string Reason { get; set; } = string.Empty;
	[Required] public string ConcurrencyStamp { get; set; } = string.Empty;
}
public class StudentRecordChangeDto : EntityDto<Guid>
{
	public string? PhotoPreviewUrl { get; set; }
	public Guid StudentId { get; set; }
	public string StudentName { get; set; } = string.Empty;
	public Guid AcademicYearId { get; set; }
	public Guid RequestedBy { get; set; }
	public string? RequestedByName { get; set; }
	public Guid? CorrectsChangeId { get; set; }
	public Guid? PolicyVersionId { get; set; }
	public string Section { get; set; } = string.Empty;
	public string Action { get; set; } = string.Empty;
	public bool IsDivisionChange { get; set; }
	public bool IsRollNumberChange { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string[]? FamilyEmailRelationships { get; set; }
	public string Reason { get; set; } = string.Empty;
	public string Status { get; set; } = string.Empty;
	public string ConcurrencyStamp { get; set; } = string.Empty;
	public DateTimeOffset EffectiveAt { get; set; }
	public DateTimeOffset? AppliedAt { get; set; }
	public DateTime CreationTime { get; set; }
	public int ApprovalCount { get; set; }
	public int RequiredApprovals { get; set; }
	public JsonElement? Before { get; set; }
	public JsonElement? Proposed { get; set; }
	public string? ExceptionCode { get; set; }
	public bool CanApprove { get; set; }
	public bool CanCancel { get; set; }
	public bool PayloadMasked { get; set; }
	public List<StudentRecordDecisionHistoryDto> Decisions { get; set; } = [];
}
public class StudentRecordDecisionHistoryDto
{
	public Guid ActorId { get; set; }
	public string? ActorName { get; set; }
	public int Stage { get; set; }
	public string Decision { get; set; } = string.Empty;
	public string Reason { get; set; } = string.Empty;
	public DateTime CreationTime { get; set; }
}
public class StudentRecordSectionSnapshotDto
{
	public string Section { get; set; } = string.Empty;
	public string Snapshot { get; set; } = string.Empty;
	public JsonElement Data { get; set; }
}
public interface IStudentRecordChangeAppService : IApplicationService
{
	Task<PagedResultDto<StudentRecordChangeDto>> GetListAsync(StudentRecordChangeQueryDto input);
	Task<StudentRecordChangeDto> GetAsync(Guid id);
	Task<StudentRecordSectionSnapshotDto> GetSnapshotAsync(Guid studentId, string section);
	Task<StudentDivisionChangeOptionsDto> GetDivisionChangeOptionsAsync(Guid studentId);
	Task<StudentRecordChangeDto> CreateDivisionChangeAsync(Guid studentId, CreateStudentDivisionChangeDto input);
	Task<StudentRecordChangeDto> CreateRollNumberChangeAsync(Guid studentId, CreateStudentRollNumberChangeDto input);
	Task<StudentRecordChangeDto> CreateAsync(CreateStudentRecordChangeDto input);
	Task<StudentRecordChangeDto> ApproveAsync(Guid id, StudentRecordDecisionDto input);
	Task<StudentRecordChangeDto> RejectAsync(Guid id, StudentRecordDecisionDto input);
	Task<StudentRecordChangeDto> CancelAsync(Guid id, StudentRecordDecisionDto input);
}
