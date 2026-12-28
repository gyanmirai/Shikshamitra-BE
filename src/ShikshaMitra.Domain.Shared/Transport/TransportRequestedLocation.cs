using System.Linq;
using Volo.Abp;

namespace ShikshaMitra.Transport;

/// <summary>A family's requested location, independent of an eventual configured stop.</summary>
public sealed record TransportRequestedLocation(
	string? Address,
	string? Landmark,
	string? Locality,
	string? GooglePlaceId,
	decimal? Latitude,
	decimal? Longitude)
{
	public bool HasDetails => !string.IsNullOrWhiteSpace(Address) || !string.IsNullOrWhiteSpace(Landmark) ||
		!string.IsNullOrWhiteSpace(Locality) || !string.IsNullOrWhiteSpace(GooglePlaceId) ||
		Latitude.HasValue && Longitude.HasValue;

	public TransportRequestedLocation Normalize()
	{
		if (Latitude.HasValue != Longitude.HasValue || Latitude is < -90 or > 90 || Longitude is < -180 or > 180)
			throw new BusinessException(TransportErrorCodes.ApplicationLocationInvalid);
		var place = Clean(GooglePlaceId, 512);
		if (place != null && place.Any(character => char.IsWhiteSpace(character) || char.IsControl(character)))
			throw new BusinessException(TransportErrorCodes.ApplicationLocationInvalid);
		return new(Clean(Address, 300), Clean(Landmark, 200), Clean(Locality, 200), place,
			place == null ? Latitude : null, place == null ? Longitude : null);
	}

	private static string? Clean(string? value, int maxLength)
	{
		if (string.IsNullOrWhiteSpace(value)) return null;
		var result = value.Trim();
		if (result.Length > maxLength)
			throw new BusinessException(TransportErrorCodes.ApplicationLocationInvalid);
		return result;
	}
}
