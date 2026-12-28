using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Threading.Tasks;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.HR.Payroll.AttendanceImports;

public interface IAttendanceDeviceEventAppService : IApplicationService
{
	Task<List<AttendanceDeviceEventDto>> SubmitAsync(AttendanceDeviceSubmissionDto input);
	Task<PagedResultDto<AttendanceDeviceEventDto>> GetListAsync(AttendanceDeviceListDto input);
	Task<AttendanceDeviceEventDto> RetryAsync(Guid id);
}

public class AttendanceDeviceSubmissionDto
{
	[Required, MaxLength(100)]
	public string IntegrationProvider { get; set; } = string.Empty;

	// Bind each entry independently so a malformed timestamp or identifier only rejects its own event.
	[Required, MinLength(1), MaxLength(100), Volo.Abp.Auditing.DisableAuditing]
	public List<JsonElement> Events { get; set; } = [];
}

public class AttendanceDeviceListDto : PagedResultRequestDto
{
	[RegularExpression("^(pending|applied|failed)$")]
	public string? Status { get; set; }
}

public class AttendanceDeviceEventDto
{
	public Guid? Id { get; set; }
	public string? IntegrationProvider { get; set; }
	public string? ExternalEventId { get; set; }
	public Guid? EmployeeId { get; set; }
	public string? EmployeeCode { get; set; }
	public DateOnly? AttendanceDate { get; set; }
	public DateTimeOffset? OccurredAt { get; set; }
	public DateTimeOffset? PairedOccurredAt { get; set; }
	public string? Direction { get; set; }
	public string Status { get; set; } = string.Empty;
	public string? ErrorCode { get; set; }
	public Guid? BatchId { get; set; }
	public bool CanRetry { get; set; }
}
