using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.Students.StudentDiary;
using Volo.Abp.AspNetCore.Mvc;

namespace ShikshaMitra.Controllers.Student;

[ApiController]
[Authorize]
[Area("app")]
[Route("api/app/student-diary")]
public sealed class StudentDiaryRemarkController(IStudentDiaryRemarkAppService service) : AbpController
{
	[HttpGet("students")]
	public Task<StudentDiaryStudentListDto> GetStaffStudentsAsync([FromQuery] GetStudentDiaryRemarksInput input) =>
		service.GetStaffStudentsAsync(input);

	[HttpGet("remarks")]
	public Task<Volo.Abp.Application.Dtos.PagedResultDto<StudentDiaryRemarkDto>> GetStaffRemarksAsync([FromQuery] GetStudentDiaryRemarksInput input) =>
		service.GetStaffRemarksAsync(input);

	[HttpGet("students/{studentId:guid}/subjects")]
	public Task<StudentDiarySubjectsDto> GetStaffSubjectsAsync(Guid studentId) =>
		service.GetStaffSubjectsAsync(studentId);

	[HttpPost("students/{studentId:guid}/remarks")]
	public Task<StudentDiaryRemarkDto> CreateAsync(Guid studentId, [FromBody] CreateStudentDiaryRemarkDto input) =>
		service.CreateAsync(studentId, input);

	[HttpPost("remarks/{id:guid}/send")]
	public Task<StudentDiaryRemarkDto> SendAsync(Guid id, [FromBody] SendStudentDiaryRemarkDto input) => service.SendAsync(id, input);

	[HttpGet("students/{studentId:guid}/guardians")]
	public Task<StudentDiaryGuardiansDto> GetGuardiansAsync(Guid studentId) => service.GetGuardiansAsync(studentId);

	[HttpGet("capabilities/me")]
	public Task<StudentDiaryCapabilitiesDto> GetMyCapabilitiesAsync() => service.GetMyCapabilitiesAsync();

	[HttpGet("categories")]
	public Task<System.Collections.Generic.List<StudentDiaryRemarkCategoryDto>> GetCategoriesAsync([FromQuery] bool includeArchived = false) => service.GetCategoriesAsync(includeArchived);

	[HttpPost("categories")]
	public Task<StudentDiaryRemarkCategoryDto> CreateCategoryAsync([FromBody] SaveStudentDiaryRemarkCategoryDto input) => service.CreateCategoryAsync(input);

	[HttpPut("categories/{id:guid}")]
	public Task<StudentDiaryRemarkCategoryDto> UpdateCategoryAsync(Guid id, [FromBody] SaveStudentDiaryRemarkCategoryDto input) => service.UpdateCategoryAsync(id, input);

	[HttpDelete("categories/{id:guid}")]
	public Task ArchiveCategoryAsync(Guid id) => service.ArchiveCategoryAsync(id);

	[HttpPut("remarks/{id:guid}")]
	public Task<StudentDiaryRemarkDto> EditAsync(Guid id, [FromBody] EditStudentDiaryRemarkDto input) =>
		service.EditAsync(id, input);

	[HttpPost("remarks/{id:guid}/withdraw")]
	public Task<StudentDiaryRemarkDto> WithdrawAsync(Guid id, [FromBody] WithdrawStudentDiaryRemarkDto input) =>
		service.WithdrawAsync(id, input);

	[HttpGet("family/remarks")]
	public Task<Volo.Abp.Application.Dtos.PagedResultDto<StudentDiaryRemarkDto>> GetFamilyRemarksAsync([FromQuery] Guid studentId, [FromQuery] int? skipCount = null, [FromQuery] int? maxResultCount = null) =>
		service.GetFamilyRemarksAsync(studentId, skipCount, maxResultCount);

	[HttpPost("family/remarks/{id:guid}/acknowledge")]
	public Task<StudentDiaryRemarkDto> AcknowledgeAsync(Guid id) => service.AcknowledgeAsync(id);

	[HttpPost("family/remarks/{id:guid}/comment")]
	public Task<StudentDiaryRemarkDto> CommentAsync(Guid id, [FromBody] ParentStudentDiaryCommentDto input) =>
		service.CommentAsync(id, input);
}
