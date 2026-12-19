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

	public EmployeeAttendanceStatusType StatusType { get; set; }
	public AttendanceRecordSource Source { get; set; } = AttendanceRecordSource.Manual;

	public Guid? EducationMediumStageId { get; set; }

	public string? Remarks { get; set; }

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
