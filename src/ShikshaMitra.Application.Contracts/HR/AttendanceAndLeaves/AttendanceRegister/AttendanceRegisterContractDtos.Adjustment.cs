using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using ShikshaMitra.Common;
using Volo.Abp.Application.Dtos;

namespace ShikshaMitra.HR.AttendanceAndLeaves.AttendanceRegister;

public class AttendanceRegisterAdjustRequest : AttendanceRegisterAdjustmentRequest
{
	public Guid? AttendanceId { get; set; }
	public Guid? EmployeeId { get; set; }
	public string? AttendanceDate { get; set; }
}

public class AttendanceRegisterBulkAdjustRequest : AttendanceRegisterAdjustmentRequest
{
	public List<Guid> AttendanceIds { get; set; } = [];
	public List<EmployeeDateInput> EmployeeDates { get; set; } = [];
}

public abstract class AttendanceRegisterAdjustmentRequest : TakeAttendance.AttendancePunchCommandDto
{
	public string? Reason { get; set; }
}

public class EmployeeDateInput
{
	public Guid EmployeeId { get; set; }
	public string AttendanceDate { get; set; } = string.Empty;
}

public class AttendanceRegisterAdjustmentResult
{
	public int UpdatedCount { get; set; }
	public int SkippedCount { get; set; }
	public IReadOnlyList<AttendanceRegisterAdjustmentRowResult> Rows { get; set; } = Array.Empty<AttendanceRegisterAdjustmentRowResult>();
}

public class AttendanceRegisterAdjustmentRowResult
{
	public Guid AttendanceId { get; set; }
	public Guid? EmployeeId { get; set; }
	public string? AttendanceDate { get; set; }
	public bool Updated { get; set; }
	public string? Reason { get; set; }
	public string? ReasonCode { get; set; }
}
