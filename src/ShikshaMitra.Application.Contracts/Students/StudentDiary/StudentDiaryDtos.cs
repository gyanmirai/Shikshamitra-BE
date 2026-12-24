using System;
using System.Collections.Generic;
using Volo.Abp.Application.Dtos;

namespace ShikshaMitra.Students.StudentDiary;

public class CreateStudentDiaryRemarkDto
{
	public DateOnly? IncidentDate { get; set; }
	public Guid? CategoryId { get; set; }
	public string Title { get; set; } = string.Empty;
	public string Text { get; set; } = string.Empty;
	public string? NextStep { get; set; }
	public Guid? SubjectId { get; set; }
	public bool SaveAsDraft { get; set; }
}

public sealed class EditStudentDiaryRemarkDto : CreateStudentDiaryRemarkDto { }

public sealed class WithdrawStudentDiaryRemarkDto
{
	public string ReplacementText { get; set; } = string.Empty;
	public string ReplacementTitle { get; set; } = string.Empty;
	public DateOnly? IncidentDate { get; set; }
	public Guid? CategoryId { get; set; }
	public string? NextStep { get; set; }
	public Guid? SubjectId { get; set; }
}

public sealed class SendStudentDiaryRemarkDto { public Guid? RecipientUserId { get; set; } }
public sealed class StudentDiaryGuardianDto : EntityDto<Guid> { public string Name { get; set; } = string.Empty; public string? Relationship { get; set; } public bool IsPrimary { get; set; } }
public sealed class StudentDiaryRemarkCategoryDto : EntityDto<Guid> { public string Name { get; set; } = string.Empty; public bool IsArchived { get; set; } public int SortOrder { get; set; } }
public sealed class SaveStudentDiaryRemarkCategoryDto { public string Name { get; set; } = string.Empty; public int SortOrder { get; set; } }
public sealed class StudentDiaryGuardiansDto { public List<StudentDiaryGuardianDto> Items { get; set; } = []; }
public sealed class StudentDiaryCapabilitiesDto
{
	public bool CanView { get; set; }
	public bool CanCreateDraft { get; set; }
	public bool CanSend { get; set; }
	public bool CanEditOwn { get; set; }
	public bool CanWithdraw { get; set; }
	public bool CanManageCategories { get; set; }
}
public sealed class StudentDiaryRemarkTimelineDto { public DateTime Time { get; set; } public string Action { get; set; } = string.Empty; public string? ActorName { get; set; } public string? Details { get; set; } }

public sealed class ParentStudentDiaryCommentDto
{
	public string Comment { get; set; } = string.Empty;
}

public sealed class StudentDiaryRemarkDto : EntityDto<Guid>
{
	public Guid StudentId { get; set; }
	public string? StudentName { get; set; }
	public Guid AcademicYearId { get; set; }
	public Guid StandardId { get; set; }
	public Guid? DivisionId { get; set; }
	public Guid? SubjectId { get; set; }
	public string? SubjectName { get; set; }
	public string Text { get; set; } = string.Empty;
	public DateOnly? IncidentDate { get; set; }
	public Guid? CategoryId { get; set; }
	public string? CategoryLabel { get; set; }
	public string? Title { get; set; }
	public string? NextStep { get; set; }
	public bool IsSent { get; set; }
	public string Status { get; set; } = "Legacy";
	public Guid? RecipientUserId { get; set; }
	public string? RecipientName { get; set; }
	public string? AuthorName { get; set; }
	public string? AuthorRole { get; set; }
	public DateTime CreationTime { get; set; }
	public DateTime? LastModificationTime { get; set; }
	public bool IsWithdrawn { get; set; }
	public Guid? ReplacementRemarkId { get; set; }
	public bool IsAcknowledged { get; set; }
	public Guid? AcknowledgedByUserId { get; set; }
	public string? AcknowledgedByName { get; set; }
	public DateTime? AcknowledgedAt { get; set; }
	public string? ParentComment { get; set; }
	public Guid? ParentCommentByUserId { get; set; }
	public string? ParentCommentByName { get; set; }
	public DateTime? ParentCommentAt { get; set; }
	public bool CanEdit { get; set; }
	public bool CanPublish { get; set; }
	public bool CanWithdraw { get; set; }
	public List<StudentDiaryRemarkTimelineDto> Timeline { get; set; } = [];
}

public sealed class GetStudentDiaryRemarksInput : PagedAndSortedResultRequestDto
{
	public Guid? StudentId { get; set; }
	public string? Filter { get; set; }
	public Guid[] StandardIds { get; set; } = [];
	public Guid? DivisionId { get; set; }
	public bool IncludeDrafts { get; set; }
}

public sealed class StudentDiaryStudentOptionDto : EntityDto<Guid>
{
	public string Name { get; set; } = string.Empty;
	public string? AdmissionNumber { get; set; }
	public Guid? StandardId { get; set; }
	public Guid? DivisionId { get; set; }
	public string? StandardName { get; set; }
	public string? DivisionName { get; set; }
}

public sealed class StudentDiaryStudentListDto : PagedResultDto<StudentDiaryStudentOptionDto>
{
}

public sealed class StudentDiarySubjectDto : EntityDto<Guid>
{
	public string Name { get; set; } = string.Empty;
}

public sealed class StudentDiarySubjectsDto
{
	public bool CanPostGeneralRemark { get; set; }
	public List<StudentDiarySubjectDto> Items { get; set; } = [];
}

public interface IStudentDiaryRemarkAppService
{
	System.Threading.Tasks.Task<StudentDiaryStudentListDto> GetStaffStudentsAsync(GetStudentDiaryRemarksInput input);
	System.Threading.Tasks.Task<StudentDiarySubjectsDto> GetStaffSubjectsAsync(Guid studentId);
	System.Threading.Tasks.Task<PagedResultDto<StudentDiaryRemarkDto>> GetStaffRemarksAsync(GetStudentDiaryRemarksInput input);
	System.Threading.Tasks.Task<StudentDiaryRemarkDto> CreateAsync(Guid studentId, CreateStudentDiaryRemarkDto input);
	System.Threading.Tasks.Task<StudentDiaryRemarkDto> SendAsync(Guid id, SendStudentDiaryRemarkDto input);
	System.Threading.Tasks.Task<StudentDiaryGuardiansDto> GetGuardiansAsync(Guid studentId);
	System.Threading.Tasks.Task<StudentDiaryCapabilitiesDto> GetMyCapabilitiesAsync();
	System.Threading.Tasks.Task<List<StudentDiaryRemarkCategoryDto>> GetCategoriesAsync(bool includeArchived = false);
	System.Threading.Tasks.Task<StudentDiaryRemarkCategoryDto> CreateCategoryAsync(SaveStudentDiaryRemarkCategoryDto input);
	System.Threading.Tasks.Task<StudentDiaryRemarkCategoryDto> UpdateCategoryAsync(Guid id, SaveStudentDiaryRemarkCategoryDto input);
	System.Threading.Tasks.Task ArchiveCategoryAsync(Guid id);
	System.Threading.Tasks.Task<StudentDiaryRemarkDto> EditAsync(Guid id, EditStudentDiaryRemarkDto input);
	System.Threading.Tasks.Task<StudentDiaryRemarkDto> WithdrawAsync(Guid id, WithdrawStudentDiaryRemarkDto input);
	System.Threading.Tasks.Task<PagedResultDto<StudentDiaryRemarkDto>> GetFamilyRemarksAsync(Guid studentId, int? skipCount = null, int? maxResultCount = null);
	System.Threading.Tasks.Task<StudentDiaryRemarkDto> AcknowledgeAsync(Guid id);
	System.Threading.Tasks.Task<StudentDiaryRemarkDto> CommentAsync(Guid id, ParentStudentDiaryCommentDto input);
}
