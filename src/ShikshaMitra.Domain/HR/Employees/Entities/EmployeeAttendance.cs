using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.Security.UserScope;
using System;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.HR.Employees;

public class EmployeeAttendance : FullAuditedEntity<Guid>, IMultiTenant, IUserScopedEntity
{
	public Guid? TenantId { get; set; }
	public Guid EmployeeId { get; set; }

	public DateOnly AttendanceDate { get; set; }

	public DateTimeOffset? TimeIn { get; set; }
	public DateTimeOffset? TimeOut { get; set; }
	public TimeOnly? SchoolLocalTimeIn { get; set; }
	public TimeOnly? SchoolLocalTimeOut { get; set; }
	public DateTimeOffset? ResolvedPunchInUtc { get; set; }
	public DateTimeOffset? ResolvedPunchOutUtc { get; set; }
	public bool? CanonicalPunchAdopted { get; set; }
	public string? AcceptedSchoolTimeZoneId { get; set; }
	public Guid? AcceptedHalfDayLeaveId { get; set; }
	public TimeOnly? AcceptedExpectedWorkStart { get; set; }
	public TimeOnly? AcceptedExpectedWorkEnd { get; set; }
	public ApprovedHalfDayAttendanceOutcome? AcceptedHalfDayOutcome { get; set; }
	public AcceptedHalfDayCaptureMode? AcceptedHalfDayCaptureMode { get; set; }
	public DateTime? PayrollFactsChangedAt { get; set; }

	public EmployeeAttendanceStatusType StatusType { get; set; }
	public AttendanceRecordSource Source { get; set; } = AttendanceRecordSource.Manual;

	public Guid? EducationMediumStageId { get; set; }

	public string? Remarks { get; set; }

	/// <summary>Why this person worked on their own holiday. The mark is a record only and adds no base pay.</summary>
	public string? HolidayWorkReason { get; set; }

	/// <summary>
	/// Not stored. Set while reading when this person's calendar no longer has the day off,
	/// so the usual shift hours and late rules apply to it again.
	/// </summary>
	public bool HolidayWorkEnded { get; set; }

	public bool IsHolidayWork => HolidayWorkReason is not null && !HolidayWorkEnded;

	public double? TotalHoursWorked
	{
		get
		{
			switch (StatusType)
			{
				case EmployeeAttendanceStatusType.FullDayLeave:
					return 0.0;
				case EmployeeAttendanceStatusType.HalfDayLeave:
					return 4.0;
				case EmployeeAttendanceStatusType.Present:
					if (!TimeIn.HasValue || !TimeOut.HasValue)
					{
						return null;
					}

					var duration = TimeOut.Value - TimeIn.Value;
					return Math.Round(duration.TotalHours, 2);

				default:
					return null;
			}
		}
	}

	public virtual Employee? Employee { get; set; }

	#region IUserScopedEntity Explicit Implementation
	Guid? IUserScopedEntity.AcademicYearId => null;
	Guid? IUserScopedEntity.EducationBoardId => null;
	Guid? IUserScopedEntity.EducationMediumId => null;
	Guid? IUserScopedEntity.EducationMediumStageId => EducationMediumStageId;
	Guid? IUserScopedEntity.StandardId => null;
	Guid? IUserScopedEntity.DivisionId => null;
	#endregion
}
