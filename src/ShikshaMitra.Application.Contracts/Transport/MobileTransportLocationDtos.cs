using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.Transport;

public record MobileTransportPlaceSuggestionDto(string PlaceId, string Label);
public record MobileTransportPlaceSearchDto(bool Available, IReadOnlyList<MobileTransportPlaceSuggestionDto> Suggestions);
public record MobileTransportPlaceDetailDto(string GooglePlaceId, string Address, decimal Latitude, decimal Longitude);

public interface IMobileTransportLocationAppService : IApplicationService
{
	Task<MobileTransportPlaceSearchDto> SearchAsync(Guid studentId, Guid? academicYearId, string query, Guid sessionToken, CancellationToken cancellationToken = default);
	Task<MobileTransportPlaceDetailDto> GetDetailsAsync(Guid studentId, Guid? academicYearId, string placeId, Guid sessionToken, CancellationToken cancellationToken = default);
}
