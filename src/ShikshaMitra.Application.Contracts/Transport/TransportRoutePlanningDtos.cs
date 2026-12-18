using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.Transport;

public class TransportRouteDraftDto
{
	private string? _startPoint;
	private string? _endPoint;

	[Required, StringLength(100)]
	public string RouteName { get; set; } = string.Empty;

	[Required, StringLength(20)]
	public string RouteCode { get; set; } = string.Empty;

	[StringLength(500)]
	public string? Description { get; set; }

	[RegularExpression("Pickup|Drop|Both")]
	public string? ServiceDirection { get; set; }

	public TransportRouteEndpointsDto? RouteEndpoints { get; set; }

	[StringLength(100)]
	public string? StartPoint
	{
		get => _startPoint;
		set
		{
			_startPoint = value;
			HasStartPoint = true;
		}
	}

	[StringLength(100)]
	public string? EndPoint
	{
		get => _endPoint;
		set
		{
			_endPoint = value;
			HasEndPoint = true;
		}
	}

	[JsonIgnore]
	public bool HasStartPoint { get; private set; }

	[JsonIgnore]
	public bool HasEndPoint { get; private set; }
}

public sealed record TransportRouteEndpointDto
{
	[Required, RegularExpression("School|Stop|Map|Legacy")]
	public required string Source { get; init; }

	[StringLength(100)]
	public string? Label { get; init; }

	public Guid? StopId { get; init; }

	[StringLength(512)]
	public string? PlaceId { get; init; }

	public decimal? Latitude { get; init; }
	public decimal? Longitude { get; init; }
}

public sealed record TransportRouteEndpointsDto(
	TransportRouteEndpointDto? PickupStart = null, TransportRouteEndpointDto? PickupEnd = null,
	TransportRouteEndpointDto? DropStart = null, TransportRouteEndpointDto? DropEnd = null);

public record TransportRoutePlanningDto(
	string PublicationStatus, bool CanPublish, bool FarePending, IReadOnlyList<TransportScheduledTripDto> ScheduledTrips);

public record TransportRouteStopOptionDto(Guid Id, string StopName, decimal? Latitude, decimal? Longitude, string? GooglePlaceId,
	decimal? StopFare = null, DateOnly? StopFareEffectiveFrom = null, bool SharedStopFare = false);

public record TransportScheduledTripDto(
	Guid Id, string Name, string Direction, IReadOnlyList<int> OperatingDays, string? StartTime, string? EndTime,
	int? SeatCapacity, Guid? VehicleId, Guid? DriverStaffId, Guid? AttendantStaffId, bool NeedsReview,
	IReadOnlyList<TransportScheduledTripStopDto> Stops, DateTime? PublishedAt, string ConcurrencyStamp);

public record TransportScheduledTripStopDto(Guid StopId, int Order, string? ArrivalTime, string? DepartureTime);

public class SaveTransportScheduledTripDto
{
	[Required, StringLength(100)]
	public string Name { get; set; } = string.Empty;

	[Required, RegularExpression("Pickup|Drop")]
	public string Direction { get; set; } = string.Empty;

	[MaxLength(7)]
	public int[] OperatingDays { get; set; } = [];

	public string? StartTime { get; set; }
	public string? EndTime { get; set; }
	public int? SeatCapacity { get; set; }
	public Guid? VehicleId { get; set; }
	public Guid? DriverStaffId { get; set; }
	public Guid? AttendantStaffId { get; set; }

	[StringLength(40)]
	public string? ConcurrencyStamp { get; set; }

	[MaxLength(100)]
	public List<TransportScheduledTripStopDto> Stops { get; set; } = [];
}

public interface ITransportRoutePlanningAppService : IApplicationService
{
	Task<TransportRouteDto> CreateDraftAsync(Guid academicMediumId, TransportRouteDraftDto input);
	Task<TransportRouteDto> UpdateDraftDetailsAsync(Guid routeId, Guid academicMediumId, TransportRouteDraftDto input);
	Task<TransportRoutePlanningDto> GetPlanningAsync(Guid routeId, Guid academicMediumId);
	Task<TransportRoutePlanningDto> PublishAsync(Guid routeId, Guid academicMediumId);
	Task<TransportScheduledTripDto> SaveTripAsync(Guid routeId, Guid academicMediumId, SaveTransportScheduledTripDto input, Guid? tripId = null);
	Task DeleteDraftTripAsync(Guid routeId, Guid academicMediumId, Guid tripId);
	Task<IReadOnlyList<TransportRouteStopOptionDto>> GetStopOptionsAsync(Guid academicMediumId, string? search);
	Task<TransportStopSchoolOriginDto?> GetSchoolLocationAsync(Guid academicMediumId);
}
