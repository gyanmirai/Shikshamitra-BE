using System;
using System.Collections.Generic;

namespace ShikshaMitra.Transport;

public record TransportTransferStopDto(Guid StopId, string StopName);
public record TransportTransferRouteDto(Guid RouteId, string RouteName,
	IReadOnlyList<TransportTransferStopDto> PickupStops, IReadOnlyList<TransportTransferStopDto> DropStops);
public record TransportTransferSeatDto(string Direction, string? VehicleName, int? Row, int? Position,
	TransportSeatLayoutDefinition? Definition);
public record TransportRouteTransferContextDto(Guid SourceAssignmentId, string Service, DateOnly SchoolDate,
	string CurrentRouteName, string? CurrentPickupStopName, string? CurrentDropStopName,
	decimal? CurrentFare, string? CurrentFeePeriod, IReadOnlyList<TransportTransferSeatDto> CurrentSeats,
	IReadOnlyList<TransportTransferRouteDto> Routes, string? BlockReason);
