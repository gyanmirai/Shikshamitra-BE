using System;
using System.Threading.Tasks;

namespace ShikshaMitra.Transport;

public interface ITransportDashboardOverviewAppService
{
	Task<TransportDashboardOverviewDto> GetOverviewAsync(Guid academicMediumId, Guid academicYearId);
	Task<TransportDashboardOverviewDto> GetTodayAsync(Guid academicYearId, DateOnly? date, Guid? routeId, string? direction);
	Task<TransportDashboardOverviewDto> GetAnalyticsAsync(Guid academicYearId, DateOnly? from, DateOnly? to, Guid? routeId, string? direction);
}

public sealed record TransportDashboardOverviewDto(
	DateTimeOffset AsOf, DateOnly ServiceDate, string? HolidayName, bool AttendanceAvailable,
	TransportDashboardTotalsDto Totals, TransportDashboardDailyOperationDto[] Operations,
	TransportDashboardAttentionDto? Attention, TransportDashboardCapacityDto[] RouteCapacity,
	TransportDashboardAttendanceDto Attendance, TransportDashboardStopDemandDto[] MostUsedStops,
	TransportDashboardZoneDemandDto ZoneDemand, TransportDashboardReminderDto[] Reminders)
{
	public TransportDashboardRouteOptionDto[]? RouteOptions { get; init; }
	public TransportDashboardActivityDto[]? RecentActivity { get; init; }
	public TransportDashboardSeatAllocationDto? SeatAllocation { get; init; }
	public TransportDashboardVehicleAvailabilityDto[]? VehicleAvailability { get; init; }
	public TransportDashboardMembershipPointDto[]? MembershipGrowth { get; init; }
	public DateOnly? From { get; init; }
	public DateOnly? To { get; init; }
	public DateOnly? SnapshotDate { get; init; }
}

public sealed record TransportDashboardTotalsDto(
	int Members, int StudentMembers, int EmployeeMembers, int Staff, int AssignedDrivers,
	int Vehicles, int ActiveVehicles, int MaintenanceVehicles, int Routes, int PublishedRoutes, int DraftRoutes)
{
	public int? Drivers { get; init; }
	public int? Attendants { get; init; }
}

public sealed record TransportDashboardDailyOperationDto(
	Guid Id, Guid? RouteId, string RouteName, string Direction, TimeOnly? StartTime, TimeOnly? EndTime,
	string? Vehicle, string? Driver, string? Status, int? UnmarkedStudentCount, bool HasAssignmentGap)
{
	public Guid ScheduledTripId => Id;
	public bool? DriverAssigned { get; init; }
	public bool? VehicleAssigned { get; init; }
}

public sealed record TransportDashboardAttentionDto(int? UnmarkedStudents,
	int AssignmentGaps, int PendingRequests, int ExpiringDocuments, int FarePending);

public sealed record TransportDashboardCapacityDto(Guid RouteId, string RouteName, int OccupiedSeats,
	int Capacity, decimal? UsagePercent, decimal? PickupUsagePercent, decimal? DropUsagePercent,
	int? PickupOccupiedSeats, int? DropOccupiedSeats);

public sealed record TransportDashboardAttendanceDto(TransportDashboardAttendancePointDto[] Daily,
	TransportDashboardAttendancePointDto[] Weekly, TransportDashboardAttendancePointDto[] Monthly);

public sealed record TransportDashboardAttendancePointDto(string Label, int Started, int Completed);

public sealed record TransportDashboardStopDemandDto(Guid StopId, string StopName, int StudentCount);

public sealed record TransportDashboardZoneCountDto(string ZoneName, int StudentCount);

public sealed record TransportDashboardZoneDemandDto(TransportDashboardZoneCountDto[] Pickup,
	TransportDashboardZoneCountDto[] Drop, TransportDashboardZoneCountDto[] Both);

public sealed record TransportDashboardReminderDto(string Id, string Type, Guid EntityId, string EntityName,
	DateOnly DueDate, string Description);

public sealed record TransportDashboardRouteOptionDto(Guid Id, string Name);

public sealed record TransportDashboardActivityDto(string Id, string Activity, string Details, DateTimeOffset OccurredAt,
	TransportDashboardActivityTargetDto? Target = null);

public sealed record TransportDashboardActivityTargetDto(string Kind, Guid Id, Guid? RouteId = null,
	Guid? ScheduledTripId = null, string? Direction = null, DateOnly? Date = null, string? Section = null);

public sealed record TransportDashboardSeatAllocationDto(int Required, int Assigned, int Unassigned);

public sealed record TransportDashboardVehicleAvailabilityDto(string VehicleType, int Active, int Maintenance);

public sealed record TransportDashboardMembershipPointDto(string Label, int Members);
