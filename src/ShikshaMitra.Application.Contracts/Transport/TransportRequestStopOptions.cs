using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Threading.Tasks;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.Transport;

public interface ITransportRequestStopOptionsAppService : IApplicationService
{
	Task<PagedResultDto<TransportRequestStopOption>> GetOptionsAsync(TransportPagedRequestDto input);
	Task<List<TransportRequestNearbyStop>> GetNearbyAsync(TransportRequestNearbyStopsInput input);
}

public sealed class TransportRequestNearbyStopsInput
{
	public Guid AcademicMediumId { get; set; }
	public Guid AcademicYearId { get; set; }
	[Range(-90, 90)]
	public decimal? Latitude { get; set; }
	[Range(-180, 180)]
	public decimal? Longitude { get; set; }
	[StringLength(512)]
	public string? GooglePlaceId { get; set; }
}

public sealed record TransportRequestStopOption(
	Guid Id,
	string StopName,
	string Landmark,
	decimal? Latitude,
	decimal? Longitude,
	string? GooglePlaceId,
	decimal ApproxKmFromSchool);

public sealed record TransportRequestNearbyStop(
	Guid StopId,
	string StopName,
	string Landmark,
	double DistanceKm,
	decimal ApproxKmFromSchool);
