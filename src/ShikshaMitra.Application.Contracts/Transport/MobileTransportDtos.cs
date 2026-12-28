using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Threading.Tasks;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.Transport;

public interface IMobileTransportAppService : IApplicationService
{
	Task<MobileTransportContextDto> GetContextAsync(Guid studentId, Guid? academicYearId);
	Task<MobileTransportOverviewDto> GetOverviewAsync(Guid studentId, Guid? academicYearId);
	Task<PagedResultDto<MobileTransportStopDto>> GetStopsAsync(Guid studentId, Guid? academicYearId, string? query, int pageNumber, int pageSize);
	Task<List<TransportRequestNearbyStop>> GetNearbyStopsAsync(Guid studentId, Guid? academicYearId, string? placeId, decimal? latitude, decimal? longitude);
	Task<List<MobileTransportRouteOptionDto>> GetRouteOptionsAsync(Guid studentId, Guid? academicYearId, string service, Guid? pickupStopId, Guid? dropStopId, DateOnly? startDate);
	Task<PagedResultDto<MobileTransportRequestDto>> GetRequestsAsync(Guid studentId, Guid? academicYearId, int pageNumber, int pageSize);
	Task<MobileTransportRequestDto> GetRequestAsync(Guid studentId, Guid? academicYearId, Guid id);
	Task<MobileTransportRequestDto> CreateRequestAsync(Guid studentId, Guid? academicYearId, MobileTransportRequestInput input);
	Task<MobileTransportRequestDto> WithdrawAsync(Guid studentId, Guid? academicYearId, Guid id);
	Task<MobileTransportJourneyDto> GetJourneyAsync(Guid studentId, Guid? academicYearId, DateOnly? date);
	Task<MobileTransportCalendarDto> GetCalendarAsync(Guid studentId, Guid? academicYearId, string month);
}

public sealed record MobileTransportYearDto(Guid Id, string Name, DateOnly StartDate, DateOnly EndDate);

public sealed record MobileTransportContextDto(Guid StudentId, Guid AcademicYearId, DateOnly SchoolDate,
	DateOnly AcademicYearStartDate, DateOnly AcademicYearEndDate, IReadOnlyList<MobileTransportYearDto> AcademicYears);

public sealed record MobileTransportOverviewDto(Guid StudentId, Guid AcademicYearId, DateOnly SchoolDate,
	string ServiceStatus, int PendingRequestCount, MobileTransportAssignmentDto? Assignment,
	MobileTransportRequestDto? LatestRequest);

public sealed record MobileTransportAssignmentDto(Guid Id, Guid MemberId, Guid RouteId, string RouteName,
	string RouteCode, string Service, decimal? FeeAmount, string? FeePeriod, DateOnly EffectiveFrom,
	DateOnly? EffectiveTo, MobileTransportAssignmentLegDto? Pickup, MobileTransportAssignmentLegDto? Drop);

public sealed record MobileTransportAssignmentLegDto(Guid? TripId, Guid StopId, string? StopName,
	TimeOnly? ScheduledTime, TimeOnly? SchoolTime, string? Vehicle, string? DriverName, string? DriverPhone,
	string? Seat);

public sealed record MobileTransportStopDto(Guid StopId, string StopName, string Landmark, decimal? Latitude,
	decimal? Longitude, string? GooglePlaceId, decimal ApproxKmFromSchool);

public sealed record MobileTransportRouteOptionDto(Guid RouteId, string RouteName, string RouteCode,
	bool CanAssign, string? ServiceCoverage, int? Capacity, int? OccupiedSeats, int? RemainingSeats,
	int? PickupRemainingSeats, int? DropRemainingSeats, decimal? EstimatedFeeAmount, string? FeePeriod,
	string? PricingModel, TimeOnly? PickupTime, TimeOnly? DropTime);

public sealed class MobileTransportRequestInput
{
	[Required] public string ApplicationType { get; set; } = string.Empty;
	[Required] public string Service { get; set; } = string.Empty;
	public DateOnly RequestedStartDate { get; set; }
	public Guid? PickupStopId { get; set; }
	public Guid? DropStopId { get; set; }
	public Guid? PreferredRouteId { get; set; }
	public TransportRequestedLocation? PickupLocation { get; set; }
	public TransportRequestedLocation? DropLocation { get; set; }
	[StringLength(500)] public string? Notes { get; set; }
	public Guid ClientRequestKey { get; set; }
}

public sealed record MobileTransportRequestDto(Guid Id, Guid AcademicYearId, string ApplicationTypeName,
	string StatusName, string? PickupType, DateOnly? RequestedStartDate, DateOnly? EffectiveStartDate,
	Guid? RequestedPickupStopId, string? RequestedPickupStopName, Guid? RequestedDropStopId,
	string? RequestedDropStopName, Guid? PreferredRouteId, string? PreferredRouteName, Guid? AssignedRouteId,
	string? AssignedRouteName, decimal? EstimatedFeeAmount, string? FeePeriod, string? Description,
	string? StatusRemarks, DateTime CreationTime, string Source, TransportRequestedLocation? RequestedPickupLocation,
	TransportRequestedLocation? RequestedDropLocation, bool CanWithdraw, Guid? MemberId, string? FinanceSyncStatus,
	Guid? OriginalRequestedPickupStopId, Guid? OriginalRequestedDropStopId, Guid? OriginalPreferredRouteId,
	Guid? AssignedPickupStopId, string? AssignedPickupStopName, Guid? AssignedDropStopId, string? AssignedDropStopName);

public sealed record MobileTransportJourneyDto(DateOnly Date, string ServiceStatus, IReadOnlyList<MobileTransportJourneyLegDto> Legs);

public sealed record MobileTransportJourneyLegDto(string Direction, string RouteName, string TripName, string? Vehicle,
	string? BoardingStop, string? DropStop, TimeOnly? PlannedBoardingTime, TimeOnly? PlannedDropTime,
	DateTimeOffset? BoardedAt, DateTimeOffset? DroppedAt, string Status, string? DidNotRideReason, string? FlagReason);

public sealed record MobileTransportCalendarDto(string Month, IReadOnlyList<MobileTransportCalendarDayDto> Days);

public sealed record MobileTransportCalendarDayDto(DateOnly Date, string PickupStatus, string DropStatus);
