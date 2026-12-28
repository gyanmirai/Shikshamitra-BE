using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.Communication;
using Volo.Abp.AspNetCore.Mvc;
using Volo.Abp.Uow;

namespace ShikshaMitra.Controllers.Communication;

[Authorize]
[Area("app")]
[Route("api/communication/family/schedules")]
public class FamilySchoolScheduleController(IFamilySchoolScheduleAppService service) : AbpControllerBase
{
	[HttpGet]
	public Task<FamilySchoolScheduleList> GetListAsync(Guid studentId, DateOnly from, DateOnly to) =>
		service.GetListAsync(studentId, from, to);

	[HttpGet("past")]
	public Task<FamilySchoolSchedulePage> GetPastAsync(Guid studentId, DateOnly before, int page = 1, int pageSize = 10) =>
		service.GetPastAsync(studentId, before, page, pageSize);

	[HttpGet("{id:guid}")]
	public Task<FamilySchoolScheduleItem> GetAsync(Guid id, Guid studentId, string occurrenceKey) =>
		service.GetAsync(id, studentId, occurrenceKey);

	[HttpPost("{id:guid}/respond")]
	[UnitOfWork(true)]
	public Task<FamilySchoolScheduleItem> RespondAsync(Guid id, [FromBody] FamilySchoolScheduleResponse input) =>
		service.RespondAsync(id, input);

	[HttpGet("{id:guid}/files/{attachmentId:guid}")]
	public async Task<IActionResult> DownloadAsync(Guid id, Guid attachmentId, Guid studentId, string occurrenceKey)
	{
		var (attachment, content) = await service.DownloadAsync(id, attachmentId, studentId, occurrenceKey);
		return File(content, attachment.ContentType, attachment.Name);
	}
}
