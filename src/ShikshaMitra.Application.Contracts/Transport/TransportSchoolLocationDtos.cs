using System.ComponentModel.DataAnnotations;
using System.Threading.Tasks;

namespace ShikshaMitra.Transport;

public sealed record TransportSchoolAddressDto(
	string SchoolName, string Address1, string Address2, string Address3,
	string City, string State, string PostalCode, string Country);

public sealed record TransportSchoolPinDto
{
	[Required, StringLength(512)] public required string PlaceId { get; init; }
	[Range(typeof(decimal), "-90", "90")] public required decimal Latitude { get; init; }
	[Range(typeof(decimal), "-180", "180")] public required decimal Longitude { get; init; }
}

public sealed record TransportSchoolLocationDto(TransportSchoolAddressDto Address, TransportSchoolPinDto? Location);
public sealed record TransportStopSchoolOriginDto(decimal Latitude, decimal Longitude);

public interface ITransportSchoolLocationAppService
{
	Task<TransportSchoolLocationDto> GetAsync();
	Task<TransportSchoolPinDto> SaveAsync(TransportSchoolPinDto input);
}
