using System;
using System.Threading.Tasks;

namespace ShikshaMitra.Transport;

public interface ITransportDashboardOverviewAppService
{
	Task<TransportDashboardOverviewDto> GetOverviewAsync(Guid academicMediumId, Guid academicYearId);
}

public sealed record TransportDashboardOverviewDto(
	DateTimeOffset AsOf, DateOnly ServiceDate, string? HolidayName, bool AttendanceAvailable,
	TransportDashboardTotalsDto Totals, TransportDashboardDailyOperationDto[] Operations,
	TransportDashboardAttentionDto Attention, TransportDashboardCapacityDto[] RouteCapacity,
	TransportDashboardAttendanceDto Attendance, TransportDashboardStopDemandDto[] MostUsedStops,
	TransportDashboardZoneDemandDto ZoneDemand, TransportDashboardReminderDto[] Reminders);

public sealed record TransportDashboardTotalsDto(
	int Members, int StudentMembers, int EmployeeMembers, int Staff, int AssignedDrivers,
	int Vehicles, int ActiveVehicles, int MaintenanceVehicles, int Routes, int PublishedRoutes, int DraftRoutes);

public sealed record TransportDashboardDailyOperationDto(
	Guid Id, Guid? RouteId, string RouteName, string Direction, TimeOnly? StartTime, TimeOnly? EndTime,
	string? Vehicle, string? Driver, string? Status, int? UnmarkedStudentCount, int? FlaggedRiderCount, bool HasAssignmentGap)
{
	public Guid ScheduledTripId => Id;
}

public sealed record TransportDashboardAttentionDto(int? FlaggedRiders, int? UnmarkedStudents,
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
