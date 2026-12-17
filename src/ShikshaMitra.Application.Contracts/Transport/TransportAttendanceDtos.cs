using System;
using System.ComponentModel.DataAnnotations;
using System.Threading.Tasks;

namespace ShikshaMitra.Transport;

public sealed class TransportAttendanceScope
{
	public Guid AcademicMediumId { get; set; }
	public Guid AcademicYearId { get; set; }
	public DateOnly? Date { get; set; }
}

public sealed record TransportAttendanceTripDto(
	Guid ScheduledTripId, string RouteName, string TripName, string Direction, string? Vehicle,
	TimeOnly? StartTime, TimeOnly? EndTime, string Status);

public sealed record TransportAttendanceDayDto(DateOnly Date, DateOnly Today, string TimeZone, TransportAttendanceTripDto[] Trips);

public sealed record TransportAttendanceDetailDto(
	TransportAttendanceTripDto Trip, string? Version, TransportAttendanceStop[] Stops, TransportAttendanceRider[] Riders);

public sealed class MarkTransportAttendanceDto
{
	[Required, StringLength(40)]
	public string Version { get; set; } = string.Empty;
	public Guid MemberId { get; set; }
	[Required]
	public Guid? StopId { get; set; }
	[Required, StringLength(20)]
	public string Action { get; set; } = string.Empty;
	[StringLength(200)]
	public string? Reason { get; set; }
}

public sealed class CloseTransportAttendanceDto
{
	[Required, StringLength(40)]
	public string Version { get; set; } = string.Empty;
	public bool BusChecked { get; set; }
}

public interface ITransportAttendanceAppService
{
	Task<TransportAttendanceDayDto> GetDayAsync(TransportAttendanceScope input);
	Task<TransportAttendanceDetailDto> GetTripAsync(TransportAttendanceScope input, Guid tripId);
	Task<TransportAttendanceDetailDto> StartAsync(TransportAttendanceScope input, Guid tripId);
	Task<TransportAttendanceDetailDto> MarkAsync(TransportAttendanceScope input, Guid tripId, MarkTransportAttendanceDto mark);
	Task<TransportAttendanceDetailDto> CloseAsync(TransportAttendanceScope input, Guid tripId, CloseTransportAttendanceDto close);
}
