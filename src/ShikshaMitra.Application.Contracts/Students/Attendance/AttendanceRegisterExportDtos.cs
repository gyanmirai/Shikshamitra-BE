using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using ShikshaMitra.Common.Files;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.Students.Attendance;

public class AttendanceReportRequest : AttendanceRegisterInput
{
	[MaxLength(32), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? ReportType { get; set; }
	[MaxLength(11), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Gender { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public AttendanceReportCriteria? Criteria { get; set; }
}

public class AttendanceReportCriteria
{
	public Guid[] BoardIds { get; set; } = [];
	public Guid[] MediumIds { get; set; } = [];
	public Guid[] ClassIds { get; set; } = [];
	public Guid[] DivisionIds { get; set; } = [];
	public string[] Genders { get; set; } = [];
	public string[] AttendanceStatuses { get; set; } = [];
	public string[] RecordingStatuses { get; set; } = [];
}

public class AttendanceRegisterExportInput : AttendanceReportRequest
{
	[Required, MaxLength(36)] public string? ClientKey { get; set; }
	[MaxLength(10)] public string Format { get; set; } = "pdf";
}

public class AttendanceReportPreviewDto
{
	public string[] Columns { get; set; } = [];
	public List<Dictionary<string, string?>> Rows { get; set; } = [];
	public int TotalCount { get; set; }
	public Dictionary<string, string>? Summary { get; set; }
}

public class AttendanceRegisterExportHistoryInput : PagedAndSortedResultRequestDto
{
	[MaxLength(32)] public string? ReportType { get; set; }
	[MaxLength(128)] public string? Search { get; set; }
}

public class AttendanceRegisterExportDto
{
	public Guid Id { get; set; }
	public string ReportType { get; set; } = "EligibleRegister";
	public AttendanceRegisterExportInput Request { get; set; } = new();
	public string FileName { get; set; } = "";
	public string Format { get; set; } = "pdf";
	public string Status { get; set; } = "Queued";
	public DateTime CreationTime { get; set; }
	public DateTime? CompletedAt { get; set; }
	public DateTimeOffset ExpiresAt { get; set; }
	public int? RowCount { get; set; }
	public string? ErrorCode { get; set; }
	public bool CanDownload { get; set; }
	public bool CanCancel { get; set; }
}

public interface IAttendanceRegisterExportAppService : IApplicationService
{
	Task<AttendanceReportPreviewDto> PreviewAsync(AttendanceReportRequest input);
	Task<AttendanceRegisterExportDto> CreateAsync(AttendanceRegisterExportInput input);
	Task<PagedResultDto<AttendanceRegisterExportDto>> GetListAsync(AttendanceRegisterExportHistoryInput input);
	Task<AttendanceRegisterExportDto> CancelAsync(Guid id);
	Task<FileDownloadResult> DownloadAsync(Guid id);
}
