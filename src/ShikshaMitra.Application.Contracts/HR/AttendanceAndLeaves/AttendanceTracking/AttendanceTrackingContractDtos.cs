using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace ShikshaMitra.HR.AttendanceAndLeaves.AttendanceTracking;

#region Enums

public enum AttendanceTrackingStatus
{
	Present = 0,
	Absent = 1,
	HalfDay = 2,
	RejectedLeave = 3,
	NotMarked = 4,
	Holiday = 5,
	ApprovedLeave = 6,
	ApprovedHalfDayLeave = 7,
	OutsideEmployment = 8,
	WeeklyOff = 9
}

#endregion

#region Date-Wise Response DTOs

public class AttendanceDateWiseResponse
{
	public int TotalCount { get; set; }
	public int CurrentPage { get; set; }
	public int PageSize { get; set; }
	public int TotalPages { get; set; }
	public AttendanceSummary Summary { get; set; } = new();
	public List<AttendanceDateWiseItem> Items { get; set; } = new();
}

public class AttendanceDateWiseItem
{
	public string EmployeeId { get; set; } = string.Empty;
	public string FullName { get; set; } = string.Empty;
	public string EmployeeIdentifier { get; set; } = string.Empty;
	public string ContactNo { get; set; } = string.Empty;

	public string? InTime { get; set; }

	public string? OutTime { get; set; }

	public string? HoursWorked { get; set; }

	public string? Remarks { get; set; }
	public AttendanceTrackingStatus Status { get; set; }
}

#endregion

#region Employee-Wise Response DTOs

public class AttendanceEmployeeWiseResponse
{
	public int TotalCount { get; set; }
	public int CurrentPage { get; set; }
	public int PageSize { get; set; }
	public int TotalPages { get; set; }
	public AttendanceSummary AttendanceSummary { get; set; } = new();
	public List<AttendanceEmployeeWiseItem> Items { get; set; } = new();
}

public class AttendanceEmployeeWiseItem
{
	public string Date { get; set; } = string.Empty;

	public string Day { get; set; } = string.Empty;

	public string? InTime { get; set; }

	public string? OutTime { get; set; }

	public string? HoursWorked { get; set; }

	public string? Description { get; set; }
	public AttendanceTrackingStatus Status { get; set; }
}

#endregion

#region Summary DTO

public class AttendanceSummary
{
	public int Present { get; set; }
	public int Absent { get; set; }
	public int HalfDay { get; set; }
	public int RejectedLeave { get; set; }
	public decimal ApprovedLeave { get; set; }
}

#endregion

#region Input DTOs

public class GetAttendanceDateWiseInput
{
	public string AttendanceDate { get; set; } = string.Empty;

	public AttendanceTrackingStatus? Status { get; set; }
	public Guid EducationMediumStageId { get; set; }
	public string? Search { get; set; }

	public int Page { get; set; } = 1;

	public int PageSize { get; set; } = 10;
}

public class GetAttendanceEmployeeWiseInput
{
	public Guid EmployeeId { get; set; }

	public string StartDate { get; set; } = string.Empty;

	public string EndDate { get; set; } = string.Empty;

	public AttendanceTrackingStatus? Status { get; set; }
	public Guid? AcademicYearId { get; set; }
	public Guid? EducationMediumStageId { get; set; }
	public string? Search { get; set; }
	public int Page { get; set; } = 1;
	public int PageSize { get; set; } = 10;
}

#endregion

#region App Service Interface

public interface IAttendanceTrackingAppService
{
	Task<AttendanceDateWiseResponse> GetDateWiseAsync(GetAttendanceDateWiseInput input);
	Task<AttendanceEmployeeWiseResponse> GetEmployeeWiseAsync(GetAttendanceEmployeeWiseInput input);
}

#endregion

