using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Students;
using ShikshaMitra.TenantSettings.EducationMediums;
using ShikshaMitra.Transport.Notifications;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.Data;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;
using Volo.Abp;

namespace ShikshaMitra.Transport;

[Authorize(ShikshaMitraSubModulePermissions.RouteManagement)]
[RemoteService(false)]
public class TransportRoutePlanningAppService(
	IRepository<TransportRoute, Guid> routes,
	IRepository<TransportScheduledTrip, Guid> trips,
	IRepository<TransportScheduledTripStop, Guid> tripStops,
	IRepository<TransportStop, Guid> stops,
	IRepository<TransportRouteStop, Guid> routeStops,
	TransportRoutePricingScope pricingAccess,
	TransportPricingModelReader pricingModel,
	TransportRouteStopPricingReader stopPricing,
	IRepository<EducationMedium, Guid> academicMedia,
	StudentScopeAccessService studentScope,
	NotificationSchoolTimeZone schoolTimeZone,
	ITransportRouteAppService legacyRoutes,
	TransportScheduleValidator validator,
	TransportRouteEndpointResolver endpointResolver,
	ITransportSettingsDependencyLock dependencyLock,
	IUnitOfWorkManager unitOfWorkManager) : ApplicationService, ITransportRoutePlanningAppService
{
	private const string PublishPermission = ShikshaMitraSubmodulePermissions.Transport.RouteManagement.Publish;
	private const string EditPermission = ShikshaMitraSubmodulePermissions.Transport.RouteManagement.Add;

	[Authorize(EditPermission)]
	public virtual async Task<TransportRouteDto> CreateDraftAsync(Guid academicMediumId, TransportRouteDraftDto input)
	{
		await EnsureMediumAsync(academicMediumId, nameof(CreateDraftAsync));
		await EnsureUniqueCodeAsync(academicMediumId, input.RouteCode, null);
		var endpoints = input.RouteEndpoints is null ? null
			: await endpointResolver.ResolveAsync(CurrentTenant.Id, academicMediumId, input.ServiceDirection, input.RouteEndpoints, null);
		var (startPoint, endPoint) = endpoints?.InPickupOrder(input.ServiceDirection) ?? (input.StartPoint, input.EndPoint);
		var route = TransportRoute.CreatePlanningDraft(GuidGenerator.Create(), CurrentTenant.Id, academicMediumId,
			input.RouteName, input.RouteCode, input.Description, startPoint, endPoint);
		if (input.ServiceDirection is { } direction) route.SetPlanningServiceDirection(direction);
		if (endpoints is not null) route.SavePlanningEndpoints(endpoints);
		await routes.InsertAsync(route, autoSave: true);
		await LazyServiceProvider.LazyGetRequiredService<TransportWorkflowNotificationCapture>().CaptureAsync(TransportNotificationEventKeys.RouteCreated, route.Id);
		return await legacyRoutes.GetAsync(route.Id, academicMediumId);
	}

	[Authorize(EditPermission)]
	public virtual async Task<TransportRouteDto> UpdateDraftDetailsAsync(Guid routeId, Guid academicMediumId, TransportRouteDraftDto input)
	{
		var route = await GetRouteAsync(routeId, academicMediumId, nameof(UpdateDraftDetailsAsync));
		await EnsureUniqueCodeAsync(academicMediumId, input.RouteCode, routeId);
		var direction = input.ServiceDirection ?? route.PlanningServiceDirection
			?? TransportRouteEndpointResolver.GetSavedDirection(route.GetPlanningEndpoints());
		var endpoints = input.RouteEndpoints is null ? null
			: await endpointResolver.ResolveAsync(CurrentTenant.Id, academicMediumId, direction, input.RouteEndpoints, route);
		if (route.IsManagedByPlanner && direction is not null && direction != route.PlanningServiceDirection)
		{
			if (endpoints is null && route.GetPlanningEndpoints() is not null)
				throw new BusinessException(TransportErrorCodes.RouteEndpointsRequired).WithData("Reason", "DirectionalEndpointsRequired");

			route.SetPlanningServiceDirection(direction);
		}
		var (startPoint, endPoint) = endpoints?.InPickupOrder(direction)
			?? (input.HasStartPoint ? input.StartPoint : route.StartPoint, input.HasEndPoint ? input.EndPoint : route.EndPoint);
		route.UpdatePlanningDetails(input.RouteName, input.RouteCode, input.Description, startPoint, endPoint, endpoints);
		await routes.UpdateAsync(route, autoSave: true);
		return await legacyRoutes.GetAsync(routeId, academicMediumId);
	}

	public virtual async Task<TransportRoutePlanningDto> GetPlanningAsync(Guid routeId, Guid academicMediumId)
	{
		var route = await GetRouteAsync(routeId, academicMediumId, nameof(GetPlanningAsync));
		var scheduled = await trips.GetListAsync(trip =>
			trip.AcademicMediumId == academicMediumId && trip.RouteId == routeId);
		var stopsByTrip = await GetStopsByTripAsync(scheduled);
		var canPublish = await AuthorizationService.IsGrantedAsync(PublishPermission);
		var farePending = await IsFarePendingAsync(routeId, academicMediumId);
		var ordered = scheduled.OrderBy(trip => trip.StartTime).ThenBy(trip => trip.Name).ThenBy(trip => trip.Id)
			.Select(trip => MapTrip(trip, stopsByTrip.GetValueOrDefault(trip.Id) ?? [])).ToList();
		return new TransportRoutePlanningDto(route.PublicationStatus, canPublish, farePending, ordered);
	}

	[Authorize(PublishPermission)]
	public virtual async Task<TransportRoutePlanningDto> PublishAsync(Guid routeId, Guid academicMediumId)
	{
		using var unit = BeginScheduleWrite();
		await dependencyLock.AcquireAsync();
		var route = await GetRouteAsync(routeId, academicMediumId, nameof(PublishAsync));
		if (!route.IsManagedByPlanner && route.Status != TransportRecordStatus.Active)
		{
			throw TransportScheduleValidator.Invalid("RouteInactive");
		}
		if (route.IsManagedByPlanner)
		{
			route.EnsurePlanningEndpoints();
		}

		var scheduled = await trips.GetListAsync(trip =>
			trip.AcademicMediumId == academicMediumId && trip.RouteId == routeId);
		var stopsByTrip = await GetStopsByTripAsync(scheduled);
		var ready = scheduled.Where(trip => TransportScheduleValidator.IsReady(trip,
			stopsByTrip.GetValueOrDefault(trip.Id) ?? [])).ToList();
		if (ready.Count == 0)
		{
			throw TransportScheduleValidator.Invalid("CompleteTripRequired");
		}
		if (route.PlanningServiceDirection is { } direction &&
			(ready.Count != scheduled.Count || !HasRequiredSchedules(direction, ready)))
		{
			throw TransportScheduleValidator.Invalid("ServiceDirectionSchedulesRequired");
		}

		var allowedStops = await GetActiveConfiguredStopsAsync(routeId, academicMediumId);
		await validator.ValidatePublicationAsync(ready, stopsByTrip, allowedStops, academicMediumId);
		var now = DateTime.UtcNow;
		var firstPublication = !route.PublishedAt.HasValue;
		await PublishRouteAsync(route, ready, now);
		await routes.UpdateAsync(route);
		foreach (var trip in ready)
		{
			trip.Publish(now);
			await trips.UpdateAsync(trip);
		}

		if (firstPublication)
			await LazyServiceProvider.LazyGetRequiredService<TransportWorkflowNotificationCapture>().CaptureAsync(TransportNotificationEventKeys.RoutePublished, route.Id);
		await unit.CompleteAsync();
		return await GetPlanningAsync(routeId, academicMediumId);
	}

	[Authorize(EditPermission)]
	public virtual async Task<TransportScheduledTripDto> SaveTripAsync(
		Guid routeId, Guid academicMediumId, SaveTransportScheduledTripDto input, Guid? tripId = null)
	{
		using var unit = BeginScheduleWrite();
		var route = await GetRouteAsync(routeId, academicMediumId, nameof(SaveTripAsync));
		var activeStops = await GetActiveConfiguredStopsAsync(routeId, academicMediumId);
		var scheduledStops = TransportScheduleValidator.ParseStops(input.Stops, activeStops);
		var trip = tripId.HasValue
			? await trips.FirstOrDefaultAsync(item =>
				item.Id == tripId && item.AcademicMediumId == academicMediumId && item.RouteId == routeId)
				?? throw new EntityNotFoundException(typeof(TransportScheduledTrip), tripId.Value)
			: NewTrip(routeId, academicMediumId, input);
		if (input.ConcurrencyStamp != null && tripId.HasValue && input.ConcurrencyStamp != trip.ConcurrencyStamp)
		{
			throw new AbpDbConcurrencyException("The scheduled trip changed. Reload it and try again.");
		}
		if (route.PlanningServiceDirection is { } direction)
		{
			if ((direction != "Both" && input.Direction != direction) ||
				(tripId.HasValue && trip.Direction != input.Direction) ||
				(!tripId.HasValue && await trips.AnyAsync(item => item.RouteId == routeId
					&& item.AcademicMediumId == academicMediumId && item.Direction == input.Direction)))
			{
				throw TransportScheduleValidator.Invalid("InvalidServiceDirectionSchedule");
			}
		}
		var start = TransportScheduleValidator.ParseTime(input.StartTime);
		var end = TransportScheduleValidator.ParseTime(input.EndTime);
		TransportScheduleValidator.ValidateSchedule(input, start, end, scheduledStops);

		var stopRows = scheduledStops.Select(stop =>
			new TransportScheduledTripStop(GuidGenerator.Create(), CurrentTenant.Id, trip.Id,
				stop.StopId, stop.Order, stop.Arrival, stop.Departure)).ToList();
		var previousDirection = trip.Direction;
		trip.UpdateSchedule(input.Name, input.Direction, input.OperatingDays.Distinct().OrderBy(day => day).ToArray(), start,
			end, input.SeatCapacity, input.VehicleId, input.DriverStaffId, input.AttendantStaffId, false);
		await validator.ValidateResourcesAsync(trip);
		if (trip.PublishedAt.HasValue)
		{
			await AuthorizationService.CheckAsync(PublishPermission);
			if (!TransportScheduleValidator.IsReady(trip, stopRows))
			{
				throw TransportScheduleValidator.Invalid("CompleteTripRequired");
			}

			await validator.ValidatePublicationAsync([trip], new Dictionary<Guid, List<TransportScheduledTripStop>>
				{ [trip.Id] = stopRows }, activeStops, academicMediumId);
		}

		if (tripId.HasValue)
		{
			var previous = await tripStops.GetListAsync(stop => stop.ScheduledTripId == trip.Id);
			await validator.ValidateLinkedRidersAsync(trip, previousDirection, stopRows, previous);
			await tripStops.DeleteManyAsync(previous);
			await unit.SaveChangesAsync();
			await trips.UpdateAsync(trip);
		}
		else
		{
			await trips.InsertAsync(trip);
		}

		await tripStops.InsertManyAsync(stopRows);
		await unit.CompleteAsync();
		return MapTrip(trip, stopRows);
	}

	[Authorize(EditPermission)]
	public virtual async Task DeleteDraftTripAsync(Guid routeId, Guid academicMediumId, Guid tripId)
	{
		using var unit = BeginScheduleWrite();
		var route = await GetRouteAsync(routeId, academicMediumId, nameof(DeleteDraftTripAsync));
		var tenantId = CurrentTenant.Id;
		TransportScheduledTrip trip;
		using (LazyServiceProvider.LazyGetRequiredService<IDataFilter>().Disable<ISoftDelete>())
		{
			trip = await trips.FirstOrDefaultAsync(item => item.Id == tripId && item.TenantId == tenantId &&
				item.AcademicMediumId == academicMediumId && item.RouteId == route.Id)
				?? throw new EntityNotFoundException(typeof(TransportScheduledTrip), tripId);
			if (!route.IsManagedByPlanner || trip.PublishedAt.HasValue || trip.LegacyDirection != null)
				throw TransportScheduleValidator.Invalid("DraftTripDeletionOnly");
			if (trip.IsDeleted)
			{
				await unit.CompleteAsync();
				return;
			}
			if (!route.IsPlanningDraft || route.PublishedAt.HasValue)
				throw TransportScheduleValidator.Invalid("DraftTripDeletionOnly");

			await validator.EnsureTripHasNoRiderLinksAsync(trip);
		}

		var tripStopRows = await tripStops.GetListAsync(stop => stop.TenantId == tenantId && stop.ScheduledTripId == trip.Id);
		await tripStops.DeleteManyAsync(tripStopRows);
		await trips.DeleteAsync(trip);
		await unit.CompleteAsync();
	}

	public virtual async Task<IReadOnlyList<TransportRouteStopOptionDto>> GetStopOptionsAsync(Guid academicMediumId, string? search)
	{
		await EnsureMediumAsync(academicMediumId, nameof(GetStopOptionsAsync));
		var query = (await stops.GetQueryableAsync())
			.Where(stop => stop.AcademicMediumId == academicMediumId && stop.Status == TransportRecordStatus.Active);
		if (!string.IsNullOrWhiteSpace(search))
		{
			var term = search.Trim().ToLowerInvariant();
			query = query.Where(stop => stop.StopName.ToLower().Contains(term) || stop.Landmark.ToLower().Contains(term));
		}

		var matchingStops = await AsyncExecuter.ToListAsync(query.OrderBy(stop => stop.StopName).ThenBy(stop => stop.Id).Take(50));
		var sharedFares = matchingStops.Count > 0 && await AuthorizationService.IsGrantedAsync(TransportSharedStopPricing.ViewPermission)
			&& await pricingAccess.FindAcademicYearIdAsync(academicMediumId) is Guid yearId
				? await stopPricing.GetLatestSharedPricesAsync(yearId, matchingStops.Select(stop => stop.Id).ToArray())
				: [];
		return matchingStops.Select(stop =>
		{
			var fare = sharedFares.GetValueOrDefault(stop.Id);
			return new TransportRouteStopOptionDto(stop.Id, stop.StopName, stop.Latitude, stop.Longitude,
				stop.GetGooglePlaceId(), fare?.Amount, fare?.EffectiveFrom, fare != null);
		}).ToList();
	}

	[Authorize(EditPermission)]
	public virtual async Task<TransportStopSchoolOriginDto?> GetSchoolLocationAsync(Guid academicMediumId)
	{
		await EnsureMediumAsync(academicMediumId, nameof(GetSchoolLocationAsync));
		var pin = await endpointResolver.GetSchoolPinAsync(CurrentTenant.Id);
		return pin is null ? null : new TransportStopSchoolOriginDto(pin.Latitude, pin.Longitude);
	}

	private async Task<bool> IsFarePendingAsync(Guid routeId, Guid academicMediumId)
	{
		if (await pricingAccess.FindAcademicYearIdAsync(academicMediumId) is not Guid yearId)
			return true;
		var today = await pricingModel.GetSchoolDateAsync(DateTime.UtcNow);
		var current = await pricingModel.ResolveAsync(yearId, today);
		if (current == null)
			return true;

		if (current.Model == nameof(TransportPricingModelType.SchoolFixed))
			return !current.Amount.HasValue;

		var assignedStopIds = await GetActiveConfiguredStopsAsync(routeId, academicMediumId);
		if (current.Model == nameof(TransportPricingModelType.DistanceBased))
		{
			var distances = await stopPricing.GetStopsWithDistanceAsync(yearId, routeId);
			return current.RatePerKm is not > 0 || !assignedStopIds.IsSubsetOf(distances);
		}

		var prices = await stopPricing.GetLatestPricesAsync(yearId, routeId, assignedStopIds, today);
		return assignedStopIds.Any(id => !prices.TryGetValue(id, out var price) || price.Amount == null);
	}

	private async Task EnsureMediumAsync(Guid academicMediumId, string operation)
	{
		await academicMedia.GetAsync(academicMediumId);
		await studentScope.EnsureCanAccessMediumAsync(academicMediumId, operation);
	}

	private async Task<TransportRoute> GetRouteAsync(Guid routeId, Guid academicMediumId, string operation)
	{
		await EnsureMediumAsync(academicMediumId, operation);
		return await routes.FirstOrDefaultAsync(route => route.Id == routeId && route.AcademicMediumId == academicMediumId)
			?? throw new EntityNotFoundException(typeof(TransportRoute), routeId);
	}

	private async Task EnsureUniqueCodeAsync(Guid academicMediumId, string code, Guid? exceptId)
	{
		var normalized = code.Trim().ToUpperInvariant();
		if (await routes.AnyAsync(route =>
			route.AcademicMediumId == academicMediumId && route.RouteCode == normalized && route.Id != exceptId))
		{
			throw new BusinessException(TransportErrorCodes.RouteAlreadyExists).WithData("RouteCode", normalized);
		}
	}

	private async Task<HashSet<Guid>> GetActiveConfiguredStopsAsync(Guid routeId, Guid academicMediumId)
	{
		var stopQuery = await stops.GetQueryableAsync();
		var routeStopQuery = await routeStops.GetQueryableAsync();
		var configuredIds = await AsyncExecuter.ToListAsync(from link in routeStopQuery
			join stop in stopQuery on link.StopId equals stop.Id
			where link.RouteId == routeId && stop.AcademicMediumId == academicMediumId
				&& stop.Status == TransportRecordStatus.Active
			select stop.Id);
		return configuredIds.ToHashSet();
	}

	private async Task<Dictionary<Guid, List<TransportScheduledTripStop>>> GetStopsByTripAsync(List<TransportScheduledTrip> scheduled)
	{
		if (scheduled.Count == 0)
		{
			return [];
		}

		var ids = scheduled.Select(trip => trip.Id).ToArray();
		var items = await tripStops.GetListAsync(stop => Enumerable.Contains(ids, stop.ScheduledTripId));
		return items.GroupBy(stop => stop.ScheduledTripId).ToDictionary(group => group.Key, group => group.ToList());
	}

	private IUnitOfWork BeginScheduleWrite() => unitOfWorkManager.Begin(new AbpUnitOfWorkOptions
		{ IsTransactional = true, IsolationLevel = IsolationLevel.Serializable }, requiresNew: true);

	private static bool HasRequiredSchedules(string direction, List<TransportScheduledTrip> schedules) =>
		direction == "Both"
			? schedules.Count == 2 && schedules.Any(item => item.Direction == "Pickup")
				&& schedules.Any(item => item.Direction == "Drop")
			: schedules.Count == 1 && schedules[0].Direction == direction;

	private TransportScheduledTrip NewTrip(Guid routeId, Guid academicMediumId, SaveTransportScheduledTripDto input) =>
		new(GuidGenerator.Create(), CurrentTenant.Id, academicMediumId, routeId, input.Name, input.Direction,
			[], null, null, null, null, null, null, false);

	private async Task PublishRouteAsync(TransportRoute route, List<TransportScheduledTrip> ready, DateTime now)
	{
		if (!route.IsManagedByPlanner)
		{
			route.PublishPlanning(now, route.RouteType, null, null, null, null);
			return;
		}

		var ordered = ready.OrderBy(trip => trip.StartTime).ThenBy(trip => trip.Id).ToList();
		var pickup = ordered.Find(trip => trip.Direction == "Pickup");
		var drop = ordered.Find(trip => trip.Direction == "Drop");
		var routeType = pickup != null && drop != null ? "both" : pickup != null ? "pickup" : "drop";
		var timezone = await schoolTimeZone.GetAsync();
		var date = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(now, timezone));
		route.PublishPlanning(now, routeType, ToLegacyTime(date, pickup?.StartTime, timezone),
			ToLegacyTime(date, pickup?.EndTime, timezone), ToLegacyTime(date, drop?.StartTime, timezone),
			ToLegacyTime(date, drop?.EndTime, timezone));
	}

	private static TransportScheduledTripDto MapTrip(TransportScheduledTrip trip, IReadOnlyList<TransportScheduledTripStop> stops) =>
		new(trip.Id, trip.Name, trip.Direction, trip.OperatingDays, FormatTime(trip.StartTime), FormatTime(trip.EndTime),
			trip.SeatCapacity, trip.VehicleId, trip.DriverStaffId, trip.AttendantStaffId, trip.NeedsReview,
			stops.OrderBy(stop => stop.Order).Select(stop =>
				new TransportScheduledTripStopDto(stop.StopId, stop.Order, FormatTime(stop.ArrivalTime),
					FormatTime(stop.DepartureTime))).ToList(), trip.PublishedAt, trip.ConcurrencyStamp);

	private static string? FormatTime(TimeOnly? time) => time?.ToString("HH:mm", CultureInfo.InvariantCulture);

	private static DateTimeOffset? ToLegacyTime(DateOnly date, TimeOnly? time, TimeZoneInfo timezone)
	{
		if (time == null)
		{
			return null;
		}

		var local = date.ToDateTime(time.Value);
		return new DateTimeOffset(local, timezone.GetUtcOffset(local)).ToUniversalTime();
	}
}
