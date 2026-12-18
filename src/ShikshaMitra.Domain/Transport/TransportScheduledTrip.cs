using System;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Transport;

public class TransportScheduledTrip : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
	public Guid? TenantId { get; private set; }
	public Guid AcademicMediumId { get; private set; }
	public Guid? AcademicYearId { get; private set; }

	public void SetAcademicYear(Guid academicYearId)
	{
		if (academicYearId == Guid.Empty || (AcademicYearId.HasValue && AcademicYearId != academicYearId))
			throw new ArgumentException("The academic year is invalid or has already been assigned.", nameof(academicYearId));
		AcademicYearId = academicYearId;
	}
	public Guid RouteId { get; private set; }
	public string Name { get; private set; } = string.Empty;
	public string Direction { get; private set; } = string.Empty;
	public int[] OperatingDays { get; private set; } = [];
	public TimeOnly? StartTime { get; private set; }
	public TimeOnly? EndTime { get; private set; }
	public int? SeatCapacity { get; private set; }
	public Guid? VehicleId { get; private set; }
	public Guid? DriverStaffId { get; private set; }
	public Guid? AttendantStaffId { get; private set; }
	public bool NeedsReview { get; private set; }
	public string? LegacyDirection { get; private set; }
	public DateTime? PublishedAt { get; private set; }

	private TransportScheduledTrip() { }

	public TransportScheduledTrip(
		Guid id, Guid? tenantId, Guid academicMediumId, Guid routeId, string name, string direction,
		int[] operatingDays, TimeOnly? startTime, TimeOnly? endTime, int? seatCapacity, Guid? vehicleId,
		Guid? driverStaffId, Guid? attendantStaffId, bool needsReview, string? legacyDirection = null) : base(id)
	{
		TenantId = tenantId;
		AcademicMediumId = academicMediumId;
		RouteId = routeId;
		LegacyDirection = legacyDirection;
		UpdateSchedule(name, direction, operatingDays, startTime, endTime, seatCapacity, vehicleId,
			driverStaffId, attendantStaffId, needsReview);
	}

	public void UpdateSchedule(
		string name, string direction, int[] operatingDays, TimeOnly? startTime, TimeOnly? endTime,
		int? seatCapacity, Guid? vehicleId, Guid? driverStaffId, Guid? attendantStaffId, bool needsReview)
	{
		Name = name.Trim();
		Direction = direction;
		OperatingDays = (int[])operatingDays.Clone();
		StartTime = startTime;
		EndTime = endTime;
		SeatCapacity = seatCapacity;
		VehicleId = vehicleId;
		DriverStaffId = driverStaffId;
		AttendantStaffId = attendantStaffId;
		NeedsReview = needsReview;
	}

	public void Publish(DateTime timestamp) => PublishedAt ??= timestamp;
}
