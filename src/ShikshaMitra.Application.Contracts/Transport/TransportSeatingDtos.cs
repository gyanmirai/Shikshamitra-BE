using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.Transport;

public sealed record TransportSeatingRouteDto(Guid RouteId, string RouteName);
public sealed record TransportSeatingTimingDto(Guid TripId, string Direction, string Name, string? StartTime,
	Guid? VehicleId, string? VehicleName, int StudentCapacity, VehicleSeatLayoutDto? Layout, string? SetupIssue,
	IReadOnlyList<TransportSeatingOccupancyDto> Occupied, int ApprovedStudentCount, Guid[] StopIds);
public sealed record TransportSeatingOccupancyDto(Guid? AllocationId, Guid? AssignmentId, int Row, int Position);
public sealed record TransportSeatingStudentDto(Guid AssignmentId, Guid StudentId, string Name, string? ClassName, string? DivisionName,
	string? PickupStop, string? DropStop, Guid[] EligibleTripIds, string? MemberCode = null);
public sealed record TransportSeatingWorkspaceDto(IReadOnlyList<TransportSeatingTimingDto> Timings,
	IReadOnlyList<TransportSeatingStudentDto> Students, bool CanEdit);
public sealed record TransportSeatSelectionDto(Guid TripId, Guid LayoutId, int Row, int Position,
	Guid? ExpectedAllocationId = null, Guid? SwapWithAllocationId = null);
public sealed class ChangeTransportSeatDto
{
	public Guid AssignmentId { get; set; }
	public DateOnly EffectiveDate { get; set; }
	public string Operation { get; set; } = "Assign";
	public List<TransportSeatSelectionDto> Selections { get; set; } = [];
}
public sealed record TransportSeatHistoryDto(Guid Id, Guid TripId, string Direction, string? VehicleName,
	int Row, int Position, DateTime EffectiveFrom, DateTime? EffectiveTo, TransportSeatLayoutDefinition Definition,
	string? RouteName = null);

public interface ITransportSeatingAppService : IApplicationService
{
	Task<List<TransportSeatingRouteDto>> GetRoutesAsync(Guid academicYearId);
	Task<TransportSeatingWorkspaceDto> GetWorkspaceAsync(Guid academicYearId, Guid routeId, DateOnly effectiveDate);
	Task ChangeAsync(Guid academicYearId, ChangeTransportSeatDto input);
	Task<List<TransportSeatHistoryDto>> GetHistoryAsync(Guid academicYearId, Guid assignmentId);
}
