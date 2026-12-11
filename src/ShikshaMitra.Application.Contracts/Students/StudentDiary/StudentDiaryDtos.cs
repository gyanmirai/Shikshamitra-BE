using System;
using System.Collections.Generic;
using Volo.Abp.Application.Dtos;

namespace ShikshaMitra.Students.StudentDiary;

public class CreateStudentDiaryRemarkDto
{
	public string Text { get; set; } = string.Empty;
	public Guid? SubjectId { get; set; }
}

public sealed class EditStudentDiaryRemarkDto : CreateStudentDiaryRemarkDto { }

public sealed class WithdrawStudentDiaryRemarkDto
{
	public string ReplacementText { get; set; } = string.Empty;
	public Guid? SubjectId { get; set; }
}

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
	public string? AuthorName { get; set; }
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
	public bool CanWithdraw { get; set; }
}

public sealed class GetStudentDiaryRemarksInput : PagedAndSortedResultRequestDto
{
	public Guid? StudentId { get; set; }
	public string? Filter { get; set; }
	public Guid[] StandardIds { get; set; } = [];
	public Guid? DivisionId { get; set; }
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
	System.Threading.Tasks.Task<StudentDiaryRemarkDto> EditAsync(Guid id, EditStudentDiaryRemarkDto input);
	System.Threading.Tasks.Task<StudentDiaryRemarkDto> WithdrawAsync(Guid id, WithdrawStudentDiaryRemarkDto input);
	System.Threading.Tasks.Task<PagedResultDto<StudentDiaryRemarkDto>> GetFamilyRemarksAsync(Guid studentId);
	System.Threading.Tasks.Task<StudentDiaryRemarkDto> AcknowledgeAsync(Guid id);
	System.Threading.Tasks.Task<StudentDiaryRemarkDto> CommentAsync(Guid id, ParentStudentDiaryCommentDto input);
}
