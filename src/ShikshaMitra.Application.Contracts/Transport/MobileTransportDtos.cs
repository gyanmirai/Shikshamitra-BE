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
	Task<MobileTransportJourneyDto> GetJourneyAsync(Guid studentId, Guid? academicYearId, DateOnly? date);
	Task<MobileTransportCalendarDto> GetCalendarAsync(Guid studentId, Guid? academicYearId, string month);
}

public sealed record MobileTransportYearDto(Guid Id, string Name, DateOnly StartDate, DateOnly EndDate);

public sealed record MobileTransportContextDto(Guid StudentId, Guid AcademicYearId, DateOnly SchoolDate,
	DateOnly AcademicYearStartDate, DateOnly AcademicYearEndDate, IReadOnlyList<MobileTransportYearDto> AcademicYears);

public sealed record MobileTransportAssignmentDto(Guid Id, Guid MemberId, Guid RouteId, string RouteName,
	string RouteCode, string Service, decimal? FeeAmount, string? FeePeriod, DateOnly EffectiveFrom,
	DateOnly? EffectiveTo, MobileTransportAssignmentLegDto? Pickup, MobileTransportAssignmentLegDto? Drop);

public sealed record MobileTransportAssignmentLegDto(Guid? TripId, Guid StopId, string? StopName,
	TimeOnly? ScheduledTime, TimeOnly? SchoolTime, string? Vehicle, string? DriverName, string? DriverPhone,
	string? Seat);

public sealed record MobileTransportJourneyDto(DateOnly Date, string ServiceStatus, IReadOnlyList<MobileTransportJourneyLegDto> Legs);

public sealed record MobileTransportJourneyLegDto(string Direction, string RouteName, string TripName, string? Vehicle,
	string? BoardingStop, string? DropStop, TimeOnly? PlannedBoardingTime, TimeOnly? PlannedDropTime,
	DateTimeOffset? BoardedAt, DateTimeOffset? DroppedAt, string Status, string? DidNotRideReason, string? FlagReason);

public sealed record MobileTransportCalendarDto(string Month, IReadOnlyList<MobileTransportCalendarDayDto> Days);

public sealed record MobileTransportCalendarDayDto(DateOnly Date, string PickupStatus, string DropStatus);
