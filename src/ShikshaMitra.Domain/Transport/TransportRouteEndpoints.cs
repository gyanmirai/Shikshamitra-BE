using System;
using Volo.Abp;

namespace ShikshaMitra.Transport;

public sealed record TransportRouteEndpoint(
	string Source, string Label, Guid? StopId = null, string? PlaceId = null);

public sealed record TransportRouteEndpoints(
	TransportRouteEndpoint? PickupStart, TransportRouteEndpoint? PickupEnd,
	TransportRouteEndpoint? DropStart, TransportRouteEndpoint? DropEnd)
{
	public (string? StartPoint, string? EndPoint) InPickupOrder(string? direction) =>
		direction == "Drop" ? (DropEnd?.Label, DropStart?.Label) : (PickupStart?.Label, PickupEnd?.Label);

	public void EnsureOneSchoolLocationPerDirection()
	{
		EnsureOneSchoolLocation(PickupStart, PickupEnd, "Pickup");
		EnsureOneSchoolLocation(DropStart, DropEnd, "Drop");
	}

	private static void EnsureOneSchoolLocation(TransportRouteEndpoint? start, TransportRouteEndpoint? end, string direction)
	{
		if (start?.Source == "School" && end?.Source == "School")
		{
			throw new BusinessException(TransportErrorCodes.RouteEndpointsRequired)
				.WithData("Reason", "MultipleSchoolLocations")
				.WithData("Direction", direction);
		}
	}
}
