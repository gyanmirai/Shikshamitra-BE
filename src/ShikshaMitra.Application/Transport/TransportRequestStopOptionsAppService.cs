using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Transport;

[Authorize(ShikshaMitraSubModulePermissions.ApplicationManagement)]
[RemoteService(false)]
public class TransportRequestStopOptionsAppService(
	IRepository<TransportStop, Guid> stopRepository,
	TransportAcademicScope academicScope) : ApplicationService, ITransportRequestStopOptionsAppService
{
	private const double NearbyRadiusKm = 3;

	public virtual async Task<PagedResultDto<TransportRequestStopOption>> GetOptionsAsync(TransportPagedRequestDto input)
	{
		input.AcademicYearId = await academicScope.ResolveYearIdAsync(input.AcademicYearId, input.AcademicMediumId);
		await academicScope.EnsureAsync(input.AcademicYearId, nameof(GetOptionsAsync));
		return await ReadOptionsAsync(input);
	}

	// The family facade calls these internal readers after validating the selected student's year.
	internal async Task<PagedResultDto<TransportRequestStopOption>> ReadOptionsAsync(TransportPagedRequestDto input)
	{
		var query = await GetActiveStopsAsync(input.AcademicYearId);
		if (!string.IsNullOrWhiteSpace(input.Search))
		{
			var search = input.Search.Trim().ToLowerInvariant();
			query = query.Where(stop => stop.StopName.ToLower().Contains(search) ||
				stop.Landmark.ToLower().Contains(search) ||
				(stop.AddressLine1 != null && stop.AddressLine1.ToLower().Contains(search)) ||
				(stop.AddressLine2 != null && stop.AddressLine2.ToLower().Contains(search)));
		}

		var count = await AsyncExecuter.CountAsync(query);
		var offset = ((long)Math.Max(input.PageNumber, 1) - 1) * input.NormalizedPageSize;
		if (offset >= count)
			return new PagedResultDto<TransportRequestStopOption>(count, []);
		var page = await AsyncExecuter.ToListAsync(query.OrderBy(stop => stop.StopName).ThenBy(stop => stop.Id)
			.Skip((int)offset).Take(input.NormalizedPageSize));
		return new PagedResultDto<TransportRequestStopOption>(count, page.Select(stop =>
			new TransportRequestStopOption(stop.Id, stop.StopName, stop.Landmark, stop.Latitude,
				stop.Longitude, stop.GetGooglePlaceId(), stop.ApproxKmFromSchool)).ToList());
	}

	public virtual async Task<List<TransportRequestNearbyStop>> GetNearbyAsync(TransportRequestNearbyStopsInput input)
	{
		input.AcademicYearId = await academicScope.ResolveYearIdAsync(input.AcademicYearId, input.AcademicMediumId);
		await academicScope.EnsureAsync(input.AcademicYearId, nameof(GetNearbyAsync));
		return await ReadNearbyAsync(input);
	}

	internal async Task<List<TransportRequestNearbyStop>> ReadNearbyAsync(TransportRequestNearbyStopsInput input)
	{
		var placeId = input.GooglePlaceId?.Trim();
		var hasCoordinates = input.Latitude.HasValue && input.Longitude.HasValue;
		if ((!hasCoordinates && string.IsNullOrEmpty(placeId)) ||
			input.Latitude.HasValue != input.Longitude.HasValue ||
			input.Latitude is < -90 or > 90 || input.Longitude is < -180 or > 180)
		{
			throw new UserFriendlyException("Select a valid location to find nearby stops.");
		}

		using var tracking = stopRepository.DisableTracking();
		var query = await GetActiveStopsAsync(input.AcademicYearId);
		if (string.IsNullOrEmpty(placeId))
		{
			// One degree of latitude spans at least 110 km. Apply this bound before calculating distance.
			var latitudeOffset = (decimal)(NearbyRadiusKm / 110);
			query = query.Where(stop => stop.Latitude >= input.Latitude - latitudeOffset &&
				stop.Latitude <= input.Latitude + latitudeOffset && stop.Longitude.HasValue);
		}
		var candidates = await AsyncExecuter.ToListAsync(query);

		return candidates
			.Select(stop => new TransportRequestNearbyStop(stop.Id, stop.StopName, stop.Landmark,
				GetMatchDistance(stop, input, placeId), stop.ApproxKmFromSchool))
			.Where(stop => stop.DistanceKm <= NearbyRadiusKm)
			.OrderBy(stop => stop.DistanceKm).ThenBy(stop => stop.StopName).ThenBy(stop => stop.StopId)
			.Take(5)
			.ToList();
	}

	private static double GetMatchDistance(TransportStop stop, TransportRequestNearbyStopsInput input, string? placeId)
	{
		if (!string.IsNullOrEmpty(placeId) && stop.GetGooglePlaceId() == placeId) return 0;
		if (input.Latitude is { } latitude && input.Longitude is { } longitude &&
			stop.Latitude is { } stopLatitude && stop.Longitude is { } stopLongitude)
			return DistanceKm(latitude, longitude, stopLatitude, stopLongitude);
		return double.PositiveInfinity;
	}

	private async Task<IQueryable<TransportStop>> GetActiveStopsAsync(Guid academicYearId)
	{
		var stops = await stopRepository.GetQueryableAsync();
		return stops.Where(stop => stop.TenantId == CurrentTenant.Id && stop.AcademicYearId == academicYearId &&
			stop.Status == TransportRecordStatus.Active);
	}

	private static double DistanceKm(decimal fromLatitude, decimal fromLongitude, decimal toLatitude, decimal toLongitude)
	{
		const double radiansPerDegree = Math.PI / 180;
		const double earthRadiusKm = 6371;
		var latitudeHalfDelta = (double)(toLatitude - fromLatitude) * radiansPerDegree / 2;
		var longitudeHalfDelta = (double)(toLongitude - fromLongitude) * radiansPerDegree / 2;
		var haversine = Math.Pow(Math.Sin(latitudeHalfDelta), 2) + Math.Pow(Math.Sin(longitudeHalfDelta), 2) *
			Math.Cos((double)fromLatitude * radiansPerDegree) * Math.Cos((double)toLatitude * radiansPerDegree);
		return 2 * earthRadiusKm * Math.Asin(Math.Sqrt(Math.Clamp(haversine, 0, 1)));
	}
}
