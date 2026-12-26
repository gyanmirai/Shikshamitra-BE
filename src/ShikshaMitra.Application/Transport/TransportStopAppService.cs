using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Transport.Notifications;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.Data;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.SettingManagement;
using Volo.Abp.Uow;

namespace ShikshaMitra.Transport;

[Authorize(ShikshaMitraSubModulePermissions.StopManagement)]
[RemoteService(false)]
public class TransportStopAppService(
	IRepository<TransportStop, Guid> stopRepository,
	IRepository<TransportZoneArea, Guid> zoneAreaRepository,
	IDataFilter<ISoftDelete> softDeleteFilter,
	IRepository<TransportRouteStop, Guid> routeStopRepository,
	IRepository<TransportScheduledTripStop, Guid> scheduledStopRepository,
	IRepository<TransportScheduledTrip, Guid> scheduledTripRepository,
	IRepository<TransportRoute, Guid> routeRepository,
	TransportAcademicScope academicScope,
	TransportSharedStopPricing sharedPricing,
	ITransportSettingsDependencyLock dependencyLock,
	ISettingManager settings
) : ApplicationService, ITransportStopAppService
{
	public async Task<List<string>> GetZoneOptionsAsync(Guid academicYearId)
	{
		await EnsureCanUseYearAsync(academicYearId, nameof(GetZoneOptionsAsync));
		var zones = await zoneAreaRepository.GetQueryableAsync();
		return await AsyncExecuter.ToListAsync(zones
			.Where(zone => zone.AcademicYearId == academicYearId && zone.IsActive)
			.OrderBy(zone => zone.Name)
			.Select(zone => zone.Name));
	}

	public async Task<TransportStopSchoolOriginDto?> GetSchoolOriginAsync(Guid academicYearId)
	{
		var tenantId = CurrentTenant.Id ?? throw new AbpAuthorizationException();
		await EnsureCanUseYearAsync(academicYearId, nameof(GetSchoolOriginAsync));
		var pin = await TransportSchoolLocationAppService.ReadSavedPinAsync(settings, tenantId);
		return pin is null ? null : new TransportStopSchoolOriginDto(pin.Latitude, pin.Longitude);
	}

	public async Task<TransportStopPricingContextDto> GetPricingContextAsync(Guid academicYearId, Guid? stopId)
	{
		await EnsureCanUseYearAsync(academicYearId, nameof(GetPricingContextAsync));
		if (stopId.HasValue)
			await GetStopForYearAsync(stopId.Value, academicYearId);
		return await sharedPricing.GetContextAsync(academicYearId, stopId);
	}

	public async Task<PagedResultDto<TransportStopDto>> GetListAsync(TransportStopListRequestDto input)
	{
		input.AcademicYearId = await academicScope.ResolveYearIdAsync(input.AcademicYearId, input.AcademicMediumId);
		await EnsureCanUseYearAsync(input.AcademicYearId, nameof(GetListAsync));

		var query = await stopRepository.GetQueryableAsync();
		query = query.Where(stop => stop.AcademicYearId == input.AcademicYearId);

		if (!string.IsNullOrWhiteSpace(input.Search))
		{
			var search = input.Search.Trim().ToLowerInvariant();
			query = query.Where(stop =>
				stop.StopName.ToLower().Contains(search) ||
				stop.Landmark.ToLower().Contains(search) ||
				(stop.ZoneId != null && stop.ZoneId.ToLower().Contains(search)));
		}

		if (!string.IsNullOrWhiteSpace(input.ZoneId))
		{
			var zoneId = input.ZoneId.Trim();
			query = query.Where(stop => stop.ZoneId == zoneId);
		}

		if (input.Status.HasValue)
		{
			query = query.Where(stop => stop.Status == input.Status.Value);
		}

		var totalCount = await AsyncExecuter.CountAsync(query);
		var items = await AsyncExecuter.ToListAsync(
			query
				.OrderBy(stop => stop.StopName)
				.Skip(input.SkipCount)
				.Take(input.NormalizedPageSize));
		var stopIds = items.Select(stop => stop.Id).ToArray();
		var routeCounts = await GetRouteCountsAsync(stopIds);
		var fares = await sharedPricing.GetVisibleFaresAsync(input.AcademicYearId, stopIds);
		return new PagedResultDto<TransportStopDto>(totalCount,
			items.Select(stop => MapStop(stop, routeCounts.GetValueOrDefault(stop.Id), fares.GetValueOrDefault(stop.Id))).ToList());
	}

	[UnitOfWork(isTransactional: true)]
	public virtual async Task<TransportStopDto> CreateAsync(Guid academicYearId, CreateUpdateTransportStopDto input)
	{
		await EnsureCanUseYearAsync(academicYearId, nameof(CreateAsync), writing: true);
		ValidateStopInput(input, input.GooglePlaceId);
		await dependencyLock.AcquireAsync();
		await EnsureStopNameIsUniqueAsync(academicYearId, input.StopName);
		var zone = NormalizeZone(input);
		await EnsureZoneSelectionAvailableAsync(academicYearId, zone);

		var stop = new TransportStop(
			GuidGenerator.Create(),
			CurrentTenant.Id,
			Guid.Empty,
			input.StopName,
			input.Landmark ?? string.Empty,
			zone,
			input.Amount,
			input.ApproxKmFromSchool,
			input.PinCode,
			input.AddressLine1,
			input.AddressLine2,
			input.Description);
		stop.SetAcademicYear(academicYearId);
		ApplyLocation(stop, input);
		var fare = await sharedPricing.SaveAsync(academicYearId, stop.Id, input, isNew: true);

		await stopRepository.InsertAsync(stop, autoSave: true);
		await LazyServiceProvider.LazyGetRequiredService<TransportWorkflowNotificationCapture>().CaptureAsync(TransportNotificationEventKeys.StopCreated, stop.Id);
		return MapStop(stop, fare: fare);
	}

	[UnitOfWork(isTransactional: true)]
	public virtual async Task<TransportStopDto> UpdateAsync(Guid stopId, Guid academicYearId, CreateUpdateTransportStopDto input)
	{
		await EnsureCanUseYearAsync(academicYearId, nameof(UpdateAsync), writing: true);
		await dependencyLock.AcquireAsync();
		var stop = await GetStopForYearAsync(stopId, academicYearId);
		ValidateStopInput(input, input.HasGooglePlaceId ? input.GooglePlaceId : stop.GetGooglePlaceId());
		if (NormalizeName(input.StopName) != NormalizeName(stop.StopName))
			await EnsureStopNameIsUniqueAsync(academicYearId, input.StopName, stopId);
		var zone = NormalizeZone(input);
		await EnsureZoneSelectionAvailableAsync(academicYearId, zone, stop.ZoneId);

		stop.UpdateDetails(
			input.StopName,
			input.Landmark ?? string.Empty,
			zone,
			input.HasAmount ? input.Amount : stop.Amount,
			input.HasApproxKmFromSchool ? input.ApproxKmFromSchool : stop.ApproxKmFromSchool,
			input.PinCode,
			input.AddressLine1,
			input.AddressLine2,
			input.Description);
		ApplyLocation(stop, input);
		var fare = await sharedPricing.SaveAsync(academicYearId, stopId, input, isNew: false);

		await stopRepository.UpdateAsync(stop, autoSave: true);
		fare ??= (await sharedPricing.GetVisibleFaresAsync(academicYearId, [stop.Id])).GetValueOrDefault(stop.Id);
		return MapStop(stop, (await GetRouteCountsAsync([stop.Id])).GetValueOrDefault(stop.Id), fare);
	}

	[UnitOfWork(isTransactional: true)]
	public virtual async Task<TransportStopDto> ChangeStatusAsync(Guid stopId, Guid academicYearId, ChangeTransportStatusDto input)
	{
		await EnsureCanUseYearAsync(academicYearId, nameof(ChangeStatusAsync), writing: true);
		await dependencyLock.AcquireAsync();
		var stop = await GetStopForYearAsync(stopId, academicYearId);
		if (input.Status != TransportRecordStatus.Active)
		{
			var routeQuery = await routeRepository.GetQueryableAsync();
			var tripQuery = await scheduledTripRepository.GetQueryableAsync();
			var stopQuery = await scheduledStopRepository.GetQueryableAsync();
			var publishedUse = from route in routeQuery
				join trip in tripQuery on route.Id equals trip.RouteId
				join scheduledStop in stopQuery on trip.Id equals scheduledStop.ScheduledTripId
				where scheduledStop.StopId == stopId && route.Status == TransportRecordStatus.Active
					&& route.AcademicYearId == academicYearId && trip.PublishedAt != null
				select scheduledStop.Id;
			if (await AsyncExecuter.AnyAsync(publishedUse))
			{
				throw new BusinessException(TransportErrorCodes.RouteStopInvalid).WithData("Reason", "StopInUse");
			}
		}
		stop.ChangeStatus(input.Status);
		await stopRepository.UpdateAsync(stop, autoSave: true);
		return MapStop(stop, (await GetRouteCountsAsync([stop.Id])).GetValueOrDefault(stop.Id));
	}

	private async Task<TransportStop> GetStopForYearAsync(Guid stopId, Guid academicYearId)
	{
		var stop = await stopRepository.FindAsync(stopId);
		if (stop == null || stop.AcademicYearId != academicYearId)
		{
			throw new EntityNotFoundException(typeof(TransportStop), stopId);
		}

		return stop;
	}

	private Task EnsureCanUseYearAsync(Guid academicYearId, string operation, bool writing = false) =>
		academicScope.EnsureAsync(academicYearId, operation, writing);

	private async Task EnsureStopNameIsUniqueAsync(Guid academicYearId, string stopName, Guid? excludingStopId = null)
	{
		var normalized = NormalizeName(stopName);
		var stops = await stopRepository.GetListAsync(stop =>
			stop.AcademicYearId == academicYearId &&
			(!excludingStopId.HasValue || stop.Id != excludingStopId.Value));

		if (stops.Any(stop => NormalizeName(stop.StopName) == normalized))
		{
			throw new BusinessException(TransportErrorCodes.StopAlreadyExists)
				.WithData("StopName", stopName)
				.WithData("AcademicYearId", academicYearId);
		}
	}

	private static void ValidateStopInput(CreateUpdateTransportStopDto input, string? googlePlaceId)
	{
		if (string.IsNullOrWhiteSpace(input.StopName))
		{
			throw new UserFriendlyException("Stop name is required.");
		}

		if (googlePlaceId is null && string.IsNullOrWhiteSpace(input.Landmark))
		{
			throw new UserFriendlyException("Landmark is required.");
		}

		if (input.Amount < 0)
		{
			throw new UserFriendlyException("Amount cannot be negative.");
		}

		if (input.ApproxKmFromSchool < 0)
		{
			throw new UserFriendlyException("Approx km from school cannot be negative.");
		}
	}

	private async Task<Dictionary<Guid, int>> GetRouteCountsAsync(Guid[] stopIds)
	{
		if (stopIds.Length == 0)
		{
			return [];
		}

		var query = await routeStopRepository.GetQueryableAsync();
		var counts = await AsyncExecuter.ToListAsync(query
			.Where(routeStop => Enumerable.Contains(stopIds, routeStop.StopId))
			.GroupBy(routeStop => routeStop.StopId)
			.Select(group => new { StopId = group.Key, Count = group.Count() }));
		return counts.ToDictionary(item => item.StopId, item => item.Count);
	}

	private static void ApplyLocation(TransportStop stop, CreateUpdateTransportStopDto input)
	{
		if (input.HasLatitude != input.HasLongitude)
		{
			throw new BusinessException(TransportErrorCodes.StopCoordinatesInvalid);
		}

		if (input.HasLatitude)
		{
			stop.SetManualLocation(input.Latitude, input.Longitude);
		}

		if (input.HasGooglePlaceId)
		{
			stop.SetGooglePlaceId(input.GooglePlaceId);
		}
	}

	private static TransportStopDto MapStop(TransportStop stop, int routesUsingStop = 0, TransportRouteStopPrice? fare = null)
	{
		return new TransportStopDto
		{
			Id = stop.Id,
			AcademicYearId = stop.AcademicYearId ?? Guid.Empty,
			AcademicMediumId = stop.AcademicMediumId,
			StopName = stop.StopName,
			Landmark = stop.Landmark,
			ZoneId = stop.ZoneId,
			Zone = stop.ZoneId,
			AddressLine1 = stop.AddressLine1,
			AddressLine2 = stop.AddressLine2,
			PinCode = stop.PinCode,
			Amount = stop.Amount,
			StopFare = fare?.Amount,
			StopFareEffectiveFrom = fare?.EffectiveFrom,
			ApproxKmFromSchool = stop.ApproxKmFromSchool,
			Description = stop.Description,
			Status = stop.Status,
			AssignedStudents = 0,
			RoutesUsingStop = routesUsingStop,
			Latitude = stop.Latitude,
			Longitude = stop.Longitude,
			GooglePlaceId = stop.GetGooglePlaceId(),
			CreationTime = stop.CreationTime,
			CreatorId = stop.CreatorId,
			LastModificationTime = stop.LastModificationTime,
			LastModifierId = stop.LastModifierId
		};
	}

	private static string NormalizeName(string value)
	{
		return string.Join(" ", value.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries))
			.ToUpperInvariant();
	}

	private static string? NormalizeZone(CreateUpdateTransportStopDto input)
	{
		return string.IsNullOrWhiteSpace(input.ZoneId)
			? input.Zone
			: input.ZoneId;
	}

	private async Task EnsureZoneSelectionAvailableAsync(Guid academicYearId, string? selection, string? existing = null)
	{
		if (string.IsNullOrWhiteSpace(selection)) return;
		var normalized = NormalizeName(selection);
		if (existing != null && normalized == NormalizeName(existing)) return;
		// Preserve legacy free-text areas, but reject new references to a stale configured zone under the settings lock.
		using var history = softDeleteFilter.Disable();
		var zones = await zoneAreaRepository.GetListAsync(zone => zone.AcademicYearId == academicYearId);
		var isId = Guid.TryParse(selection, out var selectedId);
		if (zones.Any(zone => !zone.IsDeleted && zone.IsActive &&
			(isId && zone.Id == selectedId || NormalizeName(zone.Name) == normalized))) return;
		if (zones.Any(zone => isId && zone.Id == selectedId ||
			zone.AssignedNames().Any(name => NormalizeName(name) == normalized)))
			throw new BusinessException(TransportErrorCodes.ZoneAreaUnavailable);
	}
}
