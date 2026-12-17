using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Authorization;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.SettingManagement;

namespace ShikshaMitra.Transport;

public class TransportRouteEndpointResolver(IRepository<TransportStop, Guid> stops, ISettingManager settings)
	: ITransientDependency
{
	internal static string? GetSavedDirection(TransportRouteEndpoints? endpoints)
	{
		var pickup = endpoints?.PickupStart is not null || endpoints?.PickupEnd is not null;
		var drop = endpoints?.DropStart is not null || endpoints?.DropEnd is not null;
		return (pickup, drop) switch
		{
			(true, true) => "Both",
			(true, false) => "Pickup",
			(false, true) => "Drop",
			_ => null
		};
	}

	public Task<TransportSchoolPinDto?> GetSchoolPinAsync(Guid? tenantId) =>
		TransportSchoolLocationAppService.ReadSavedPinAsync(settings, tenantId ?? throw new AbpAuthorizationException());

	public async Task<TransportRouteEndpoints> ResolveAsync(Guid? tenantId, Guid academicMediumId, string? direction,
		TransportRouteEndpointsDto input, TransportRoute? previous)
	{
		var pickup = direction is "Pickup" or "Both";
		var drop = direction is "Drop" or "Both";
		if (!pickup && !drop)
			throw Invalid("ServiceDirectionRequired");

		var selected = new[]
		{
			pickup ? input.PickupStart : null, pickup ? input.PickupEnd : null,
			drop ? input.DropStart : null, drop ? input.DropEnd : null
		};
		var stopIds = selected.Where(point => point is { Source: "Stop", StopId: not null })
			.Select(point => point!.StopId!.Value).Distinct().ToArray();
		var activeStops = stopIds.Length == 0
			? new Dictionary<Guid, TransportStop>()
			: (await stops.GetListAsync(stop => stop.TenantId == tenantId && stop.AcademicMediumId == academicMediumId
				&& stop.Status == TransportRecordStatus.Active && Enumerable.Contains(stopIds, stop.Id))).ToDictionary(stop => stop.Id);
		var hasSchoolGate = selected.Any(point => point?.Source == "School")
			&& await GetSchoolPinAsync(tenantId) is not null;
		var priorEndpoints = previous?.GetPlanningEndpoints();

		string? LegacyLabel(TransportRouteEndpoint? saved, string? label) =>
			priorEndpoints is null ? label : saved is { Source: "Legacy" } ? saved.Label : null;

		return new TransportRouteEndpoints(
			pickup ? Resolve(input.PickupStart, "pickupStart", LegacyLabel(priorEndpoints?.PickupStart, previous?.StartPoint)) : null,
			pickup ? Resolve(input.PickupEnd, "pickupEnd", LegacyLabel(priorEndpoints?.PickupEnd, previous?.EndPoint)) : null,
			drop ? Resolve(input.DropStart, "dropStart", LegacyLabel(priorEndpoints?.DropStart, previous?.EndPoint)) : null,
			drop ? Resolve(input.DropEnd, "dropEnd", LegacyLabel(priorEndpoints?.DropEnd, previous?.StartPoint)) : null);

		TransportRouteEndpoint Resolve(TransportRouteEndpointDto? point, string field, string? legacyLabel)
		{
			return point?.Source switch
			{
				"School" when hasSchoolGate => new("School", "School bus gate"),
				"School" => throw Invalid("SchoolLocationRequired", field),
				"Stop" when point.StopId is { } id && activeStops.TryGetValue(id, out var stop)
					=> new("Stop", stop.StopName, StopId: stop.Id),
				"Stop" => throw new BusinessException(TransportErrorCodes.RouteStopInvalid).WithData("Endpoint", field),
				"Map" when point.PlaceId is { Length: > 0 } placeId
					&& !placeId.Any(character => char.IsWhiteSpace(character) || char.IsControl(character))
					=> new("Map", "Google Maps location", PlaceId: placeId),
				"Legacy" when !string.IsNullOrEmpty(legacyLabel) && point.Label?.Trim() == legacyLabel
					=> new("Legacy", legacyLabel),
				_ => throw Invalid("InvalidEndpoint", field)
			};
		}
	}

	private static BusinessException Invalid(string reason, string? field = null)
	{
		var error = new BusinessException(TransportErrorCodes.RouteEndpointsRequired).WithData("Reason", reason);
		return field is null ? error : error.WithData("Endpoint", field);
	}
}
