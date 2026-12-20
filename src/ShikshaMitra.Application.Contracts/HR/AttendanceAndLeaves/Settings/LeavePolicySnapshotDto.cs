using System;

namespace ShikshaMitra.HR.AttendanceAndLeaves.Settings;

public class LeavePolicySnapshotDto : LeavePolicyCreateRequest
{
	public int SchemaVersion { get; set; } = 1;
	public Guid Id { get; set; }
	public Guid AcademicYearId { get; set; }
	public int Version { get; set; }
}
