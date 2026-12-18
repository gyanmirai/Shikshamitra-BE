using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Students;
using ShikshaMitra.TenantSettings.EducationMediums;
using ShikshaMitra.Transport.Notifications;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.SettingManagement;
using Volo.Abp.Uow;
using Volo.Abp;

namespace ShikshaMitra.Transport;

[Authorize(ShikshaMitraSubModulePermissions.StopManagement)]
[RemoteService(false)]
public class TransportStopAppService(
	IRepository<TransportStop, Guid> stopRepository,
	IRepository<TransportZoneArea, Guid> zoneAreaRepository,
	IRepository<TransportRouteStop, Guid> routeStopRepository,
	IRepository<TransportScheduledTripStop, Guid> scheduledStopRepository,
	IRepository<TransportScheduledTrip, Guid> scheduledTripRepository,
	IRepository<TransportRoute, Guid> routeRepository,
	IRepository<EducationMedium, Guid> academicMediumRepository,
	StudentScopeAccessService studentScopeAccessService,
	TransportSharedStopPricing sharedPricing,
	ISettingManager settings
) : ApplicationService, ITransportStopAppService
{
	public async Task<List<string>> GetZoneOptionsAsync(Guid academicMediumId)
	{
		await EnsureCanUseMediumAsync(academicMediumId, nameof(GetZoneOptionsAsync));
		var zones = await zoneAreaRepository.GetQueryableAsync();
		return await AsyncExecuter.ToListAsync(zones
			.Where(zone => zone.AcademicMediumId == academicMediumId && zone.IsActive)
			.OrderBy(zone => zone.Name)
			.Select(zone => zone.Name));
	}

	public async Task<TransportStopSchoolOriginDto?> GetSchoolOriginAsync(Guid academicMediumId)
	{
		var tenantId = CurrentTenant.Id ?? throw new AbpAuthorizationException();
		await EnsureCanUseMediumAsync(academicMediumId, nameof(GetSchoolOriginAsync));
		var pin = await TransportSchoolLocationAppService.ReadSavedPinAsync(settings, tenantId);
		return pin is null ? null : new TransportStopSchoolOriginDto(pin.Latitude, pin.Longitude);
	}

	public async Task<TransportStopPricingContextDto> GetPricingContextAsync(Guid academicMediumId, Guid? stopId)
	{
		await EnsureCanUseMediumAsync(academicMediumId, nameof(GetPricingContextAsync));
		if (stopId.HasValue)
			await GetStopForMediumAsync(stopId.Value, academicMediumId);
		return await sharedPricing.GetContextAsync(academicMediumId, stopId);
	}

	public async Task<PagedResultDto<TransportStopDto>> GetListAsync(TransportStopListRequestDto input)
	{
		await EnsureCanUseMediumAsync(input.AcademicMediumId, nameof(GetListAsync));

		var query = await stopRepository.GetQueryableAsync();
		query = query.Where(stop => stop.AcademicMediumId == input.AcademicMediumId);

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
		var fares = await sharedPricing.GetVisibleFaresAsync(input.AcademicMediumId, stopIds);
		return new PagedResultDto<TransportStopDto>(totalCount,
			items.Select(stop => MapStop(stop, routeCounts.GetValueOrDefault(stop.Id), fares.GetValueOrDefault(stop.Id))).ToList());
	}

	[UnitOfWork(isTransactional: true)]
	public virtual async Task<TransportStopDto> CreateAsync(Guid academicMediumId, CreateUpdateTransportStopDto input)
	{
		await EnsureCanUseMediumAsync(academicMediumId, nameof(CreateAsync));
		ValidateStopInput(input, input.GooglePlaceId);
		await EnsureStopNameIsUniqueAsync(academicMediumId, input.StopName);

		var stop = new TransportStop(
			GuidGenerator.Create(),
			CurrentTenant.Id,
			academicMediumId,
			input.StopName,
			input.Landmark ?? string.Empty,
			NormalizeZone(input),
			input.Amount,
			input.ApproxKmFromSchool,
			input.PinCode,
			input.AddressLine1,
			input.AddressLine2,
			input.Description);
		ApplyLocation(stop, input);
		var fare = await sharedPricing.SaveAsync(academicMediumId, stop.Id, input, isNew: true);

		await stopRepository.InsertAsync(stop, autoSave: true);
		await LazyServiceProvider.LazyGetRequiredService<TransportWorkflowNotificationCapture>().CaptureAsync(TransportNotificationEventKeys.StopCreated, stop.Id);
		return MapStop(stop, fare: fare);
	}

	[UnitOfWork(isTransactional: true)]
	public virtual async Task<TransportStopDto> UpdateAsync(Guid stopId, Guid academicMediumId, CreateUpdateTransportStopDto input)
	{
		await EnsureCanUseMediumAsync(academicMediumId, nameof(UpdateAsync));
		var stop = await GetStopForMediumAsync(stopId, academicMediumId);
		ValidateStopInput(input, input.HasGooglePlaceId ? input.GooglePlaceId : stop.GetGooglePlaceId());
		await EnsureStopNameIsUniqueAsync(academicMediumId, input.StopName, stopId);

		stop.UpdateDetails(
			input.StopName,
			input.Landmark ?? string.Empty,
			NormalizeZone(input),
			input.HasAmount ? input.Amount : stop.Amount,
			input.HasApproxKmFromSchool ? input.ApproxKmFromSchool : stop.ApproxKmFromSchool,
			input.PinCode,
			input.AddressLine1,
			input.AddressLine2,
			input.Description);
		ApplyLocation(stop, input);
		var fare = await sharedPricing.SaveAsync(academicMediumId, stopId, input, isNew: false);

		await stopRepository.UpdateAsync(stop, autoSave: true);
		fare ??= (await sharedPricing.GetVisibleFaresAsync(academicMediumId, [stop.Id])).GetValueOrDefault(stop.Id);
		return MapStop(stop, (await GetRouteCountsAsync([stop.Id])).GetValueOrDefault(stop.Id), fare);
	}

	public async Task<TransportStopDto> ChangeStatusAsync(Guid stopId, Guid academicMediumId, ChangeTransportStatusDto input)
	{
		await EnsureCanUseMediumAsync(academicMediumId, nameof(ChangeStatusAsync));
		var stop = await GetStopForMediumAsync(stopId, academicMediumId);
		if (input.Status != TransportRecordStatus.Active)
		{
			var routeQuery = await routeRepository.GetQueryableAsync();
			var tripQuery = await scheduledTripRepository.GetQueryableAsync();
			var stopQuery = await scheduledStopRepository.GetQueryableAsync();
			var publishedUse = from route in routeQuery
				join trip in tripQuery on route.Id equals trip.RouteId
				join scheduledStop in stopQuery on trip.Id equals scheduledStop.ScheduledTripId
				where scheduledStop.StopId == stopId && route.Status == TransportRecordStatus.Active
					&& route.AcademicMediumId == academicMediumId && trip.PublishedAt != null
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

	private async Task<TransportStop> GetStopForMediumAsync(Guid stopId, Guid academicMediumId)
	{
		var stop = await stopRepository.FindAsync(stopId);
		if (stop == null || stop.AcademicMediumId != academicMediumId)
		{
			throw new EntityNotFoundException(typeof(TransportStop), stopId);
		}

		return stop;
	}

	private async Task EnsureCanUseMediumAsync(Guid academicMediumId, string operation)
	{
		await academicMediumRepository.GetAsync(academicMediumId);
		await studentScopeAccessService.EnsureCanAccessMediumAsync(academicMediumId, operation);
	}

	private async Task EnsureStopNameIsUniqueAsync(Guid academicMediumId, string stopName, Guid? excludingStopId = null)
	{
		var normalized = NormalizeName(stopName);
		var stops = await stopRepository.GetListAsync(stop =>
			stop.AcademicMediumId == academicMediumId &&
			(!excludingStopId.HasValue || stop.Id != excludingStopId.Value));

		if (stops.Any(stop => NormalizeName(stop.StopName) == normalized))
		{
			throw new BusinessException(TransportErrorCodes.StopAlreadyExists)
				.WithData("StopName", stopName)
				.WithData("AcademicMediumId", academicMediumId);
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
}
