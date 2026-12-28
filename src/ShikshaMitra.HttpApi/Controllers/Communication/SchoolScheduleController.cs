using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.Communication;
using Volo.Abp.Application.Dtos;
using Volo.Abp.AspNetCore.Mvc;
using Volo.Abp.Content;
using Volo.Abp.Uow;

namespace ShikshaMitra.Controllers.Communication;

[Authorize]
[Area("app")]
[Route("api/communication/schedules")]
public class SchoolScheduleController(ISchoolScheduleAppService service) : AbpControllerBase
{
	[HttpGet("manage-access")]
	public async Task<object> GetManageAccessAsync(Guid academicYearId) => new { CanManage = await service.CanManageAsync(academicYearId) };

	[HttpGet("categories")]
	public Task<List<SchoolScheduleCategoryDto>> GetCategoriesAsync(Guid academicYearId, string kind) => service.GetCategoriesAsync(academicYearId, kind);

	[HttpGet("staff")]
	public Task<List<CommunicationGroupAudienceDto>> FindStaffAsync(Guid academicYearId, string? search) => service.FindStaffAsync(academicYearId, search);

	[HttpGet]
	public Task<SchoolScheduleWorkspaceResult> GetListAsync(Guid academicYearId, int skipCount = 0, int maxResultCount = 10,
		string? status = null, string? search = null, string? sort = null, bool descending = false,
		[FromQuery] AcademicAudienceFilter? academicScope = null, string? columnFilters = null) =>
		service.GetListAsync(academicYearId, skipCount, maxResultCount, status, search, sort, descending, academicScope, columnFilters);

	[HttpGet("calendar")]
	public Task<List<SchoolScheduleCalendarItem>> GetCalendarAsync(Guid academicYearId, DateTime from, DateTime to,
		string? status = null, [FromQuery] AcademicAudienceFilter? academicScope = null) =>
		service.GetCalendarAsync(academicYearId, CalendarBoundary(from), CalendarBoundary(to), status, academicScope);

	// Date-only callers retain the existing UTC-midnight window; timestamps preserve their instant.
	private static DateTimeOffset CalendarBoundary(DateTime date) => new(date.Kind == DateTimeKind.Unspecified
		? DateTime.SpecifyKind(date, DateTimeKind.Utc) : date.ToUniversalTime());

	[HttpGet("rooms")]
	public Task<List<SchoolScheduleRoom>> GetRoomsAsync(Guid academicYearId, DateTime localDate) => service.GetRoomsAsync(academicYearId, localDate);

	[HttpPost("suggest")]
	public Task<List<SchoolScheduleSuggestion>> SuggestAsync([FromBody] SchoolScheduleInput input) => service.SuggestAsync(input);

	[HttpGet("{id:guid}")]
	public Task<SchoolScheduleDetail> GetAsync(Guid id, string? occurrenceKey = null) => service.GetAsync(id, occurrenceKey);

	[HttpGet("{id:guid}/delivery-summary")]
	public Task<SchoolScheduleDeliverySummary> GetDeliverySummaryAsync(Guid id) => service.GetDeliverySummaryAsync(id);

	[HttpGet("{id:guid}/deliveries")]
	public Task<SchoolScheduleDeliveryList> GetDeliveriesAsync(Guid id, Guid academicYearId, string? occurrenceKey, string status,
		string? search = null, int skipCount = 0, int maxResultCount = 10) =>
		service.GetDeliveriesAsync(id, academicYearId, occurrenceKey, status, search, skipCount, maxResultCount);

	[HttpPost("{id:guid}/deliveries/retry")]
	[UnitOfWork(true)]
	public Task<int> RetryDeliveriesAsync(Guid id, [FromBody] SchoolScheduleDeliveryRetry input) => service.RetryDeliveriesAsync(id, input);

	[HttpPost("preview")]
	public Task<SchoolSchedulePreview> PreviewAsync([FromBody] SchoolScheduleInput input) => service.PreviewAsync(input);

	[HttpPost("save")]
	[UnitOfWork(true)]
	public Task<SchoolScheduleDetail> SaveAsync([FromBody] SchoolScheduleSave input) => service.SaveAsync(input);

	[HttpPost("{id:guid}/cancel")]
	[UnitOfWork(true)]
	public Task CancelAsync(Guid id, [FromBody] SchoolScheduleCancel input) => service.CancelAsync(id, input);

	[HttpPost("{id:guid}/respond")]
	[UnitOfWork(true)]
	public Task RespondAsync(Guid id, [FromBody] SchoolScheduleResponse input) => service.RespondAsync(id, input);

	[HttpPut("{id:guid}/resources")]
	[UnitOfWork(true)]
	public Task SetResourcesAsync(Guid id, [FromBody] SchoolScheduleResources input) => service.SetResourcesAsync(id, input);

	[HttpPost("{id:guid}/files")]
	[RequestSizeLimit(6 * 1024 * 1024)]
	public async Task<SchoolScheduleAttachment> UploadAsync(Guid id, [FromQuery] Guid academicYearId, IFormFile file)
	{
		using var content = new RemoteStreamContent(file.OpenReadStream(), file.FileName, file.ContentType, file.Length);
		return await service.UploadAsync(id, academicYearId, content);
	}

	[HttpGet("{id:guid}/files/{attachmentId:guid}")]
	public async Task<IActionResult> DownloadAsync(Guid id, Guid attachmentId, string? occurrenceKey)
	{
		var (attachment, content) = await service.DownloadAsync(id, attachmentId, occurrenceKey);
		return File(content, attachment.ContentType, attachment.Name);
	}
}
