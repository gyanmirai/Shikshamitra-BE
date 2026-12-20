using System;
using System.Collections.Generic;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public class AttendanceImportPreviewCacheItem
{
	internal const int CurrentVersion = 1;
	internal static string GetKey(Guid? tenantId, string token) =>
		$"AttendanceImportPreview:Tenant:{tenantId ?? Guid.Empty}:Token:{token}";

	public string Token { get; set; } = string.Empty;
	public Guid? TenantId { get; set; }
	public Guid UserId { get; set; }
	public Guid ImportBatchId { get; set; }
	public int Version { get; set; }
	public AttendanceRolloutSettings? RolloutSettings { get; set; }
	public List<AttendanceImportPreviewCacheRow> Rows { get; set; } = [];
}

public class AttendanceImportPreviewCacheRow
{
	public Guid EmployeeId { get; set; }
	public DateOnly AttendanceDate { get; set; }
	public string? Action { get; set; }
	public Guid? ExistingAttendanceId { get; set; }
	public DateTime? AttendanceLastModifiedAt { get; set; }
	public AttendanceCaptureMode CaptureMode { get; set; }
	public DateTimeOffset? TimeIn { get; set; }
	public DateTimeOffset? TimeOut { get; set; }
	public EmployeeAttendanceStatusType StatusType { get; set; }
	public EmployeeAttendanceStatusType RequestedStatus { get; set; }
	public AttendanceImportedPunchFacts? PunchFacts { get; set; }
	public AttendanceImportReviewBasis? ReviewBasis { get; set; }
	public string? Remarks { get; set; }
}
