using System;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Transport.Notifications;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.Data;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;

namespace ShikshaMitra.Transport;

[Authorize(ShikshaMitraSubModulePermissions.RouteManagement)]
[RemoteService(false)]
public class TransportRoutePlanningAppService(
	IRepository<TransportRoute, Guid> routes,
	IRepository<TransportScheduledTrip, Guid> trips,
	IRepository<TransportScheduledTripStop, Guid> tripStops,
	IRepository<TransportStop, Guid> stops,
	IRepository<TransportRouteStop, Guid> routeStops,
	TransportPricingModelReader pricingModel,
	TransportRouteStopPricingReader stopPricing,
	TransportAcademicScope academicScope,
	NotificationSchoolTimeZone schoolTimeZone,
	ITransportRouteAppService legacyRoutes,
	TransportScheduleValidator validator,
	TransportRouteEndpointResolver endpointResolver,
	ITransportSettingsDependencyLock dependencyLock) : ApplicationService, ITransportRoutePlanningAppService
{
	private const string PublishPermission = ShikshaMitraSubmodulePermissions.Transport.RouteManagement.Publish;
	private const string EditPermission = ShikshaMitraSubmodulePermissions.Transport.RouteManagement.Add;

	[Authorize(EditPermission)]
	[UnitOfWork(isTransactional: true)]
	public virtual async Task<TransportRouteDto> CreateDraftAsync(Guid academicYearId, TransportRouteDraftDto input)
	{
		await academicScope.EnsureAsync(academicYearId, nameof(CreateDraftAsync), writing: true);
		await dependencyLock.AcquireAsync();
		await EnsureUniqueCodeAsync(academicYearId, input.RouteCode, null);
		var endpoints = input.RouteEndpoints is null ? null
			: await endpointResolver.ResolveAsync(CurrentTenant.Id, academicYearId, input.ServiceDirection, input.RouteEndpoints, null);
		var (startPoint, endPoint) = endpoints?.InPickupOrder(input.ServiceDirection) ?? (input.StartPoint, input.EndPoint);
		var route = TransportRoute.CreatePlanningDraft(GuidGenerator.Create(), CurrentTenant.Id, Guid.Empty,
			input.RouteName, input.RouteCode, input.Description, startPoint, endPoint);
		route.SetAcademicYear(academicYearId);
		if (input.ServiceDirection is { } direction) route.SetPlanningServiceDirection(direction);
		if (endpoints is not null) route.SavePlanningEndpoints(endpoints);
		await routes.InsertAsync(route, autoSave: true);
		await LazyServiceProvider.LazyGetRequiredService<TransportWorkflowNotificationCapture>().CaptureAsync(TransportNotificationEventKeys.RouteCreated, route.Id);
		return await legacyRoutes.GetAsync(route.Id, academicYearId);
	}

	[Authorize(EditPermission)]
	[UnitOfWork(isTransactional: true)]
	public virtual async Task<TransportRouteDto> UpdateDraftDetailsAsync(Guid routeId, Guid academicYearId, TransportRouteDraftDto input)
	{
		await dependencyLock.AcquireAsync();
		var route = await GetRouteAsync(routeId, academicYearId, nameof(UpdateDraftDetailsAsync), writing: true);
		if (!string.Equals(route.RouteCode, input.RouteCode?.Trim(), StringComparison.OrdinalIgnoreCase))
			await EnsureUniqueCodeAsync(academicYearId, input.RouteCode, routeId);
		var direction = input.ServiceDirection ?? route.PlanningServiceDirection
			?? TransportRouteEndpointResolver.GetSavedDirection(route.GetPlanningEndpoints());
		var endpoints = input.RouteEndpoints is null ? null
			: await endpointResolver.ResolveAsync(CurrentTenant.Id, academicYearId, direction, input.RouteEndpoints, route);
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
		return await legacyRoutes.GetAsync(routeId, academicYearId);
	}

	public virtual async Task<TransportRoutePlanningDto> GetPlanningAsync(Guid routeId, Guid academicYearId)
	{
		var route = await GetRouteAsync(routeId, academicYearId, nameof(GetPlanningAsync));
		var scheduled = await trips.GetListAsync(trip =>
			trip.AcademicYearId == academicYearId && trip.RouteId == routeId);
		var stopsByTrip = await GetStopsByTripAsync(scheduled);
		var canPublish = await AuthorizationService.IsGrantedAsync(PublishPermission);
		var farePending = await IsFarePendingAsync(routeId, academicYearId);
		var ordered = scheduled.OrderBy(trip => trip.StartTime).ThenBy(trip => trip.Name).ThenBy(trip => trip.Id)
			.Select(trip => MapTrip(trip, stopsByTrip.GetValueOrDefault(trip.Id) ?? [])).ToList();
		return new TransportRoutePlanningDto(route.PublicationStatus, canPublish, farePending, ordered);
	}

	[Authorize(PublishPermission)]
	[UnitOfWork(isTransactional: true, isolationLevel: IsolationLevel.Serializable)]
	public virtual async Task<TransportRoutePlanningDto> PublishAsync(Guid routeId, Guid academicYearId)
	{
		await dependencyLock.AcquireAsync();
		var route = await GetRouteAsync(routeId, academicYearId, nameof(PublishAsync), writing: true);
		if (!route.IsManagedByPlanner && route.Status != TransportRecordStatus.Active)
		{
			throw TransportScheduleValidator.Invalid("RouteInactive");
		}
		if (route.IsManagedByPlanner)
		{
			route.EnsurePlanningEndpoints();
		}

		var scheduled = await trips.GetListAsync(trip =>
			trip.AcademicYearId == academicYearId && trip.RouteId == routeId);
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

		var allowedStops = await GetActiveConfiguredStopsAsync(routeId, academicYearId);
		await validator.ValidatePublicationAsync(ready, stopsByTrip, allowedStops, academicYearId);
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
		await CurrentUnitOfWork!.SaveChangesAsync();
		return await GetPlanningAsync(routeId, academicYearId);
	}

	[Authorize(EditPermission)]
	[UnitOfWork(isTransactional: true, isolationLevel: IsolationLevel.Serializable)]
	public virtual async Task<TransportScheduledTripDto> SaveTripAsync(
		Guid routeId, Guid academicYearId, SaveTransportScheduledTripDto input, Guid? tripId = null)
	{
		await dependencyLock.AcquireAsync();
		var route = await GetRouteAsync(routeId, academicYearId, nameof(SaveTripAsync), writing: true);
		var activeStops = await GetActiveConfiguredStopsAsync(routeId, academicYearId);
		var scheduledStops = TransportScheduleValidator.ParseStops(input.Stops, activeStops);
		var trip = tripId.HasValue
			? await trips.FirstOrDefaultAsync(item =>
				item.Id == tripId && item.AcademicYearId == academicYearId && item.RouteId == routeId)
				?? throw new EntityNotFoundException(typeof(TransportScheduledTrip), tripId.Value)
			: NewTrip(routeId, academicYearId, input);
		if (input.ConcurrencyStamp != null && tripId.HasValue && input.ConcurrencyStamp != trip.ConcurrencyStamp)
		{
			throw new AbpDbConcurrencyException("The scheduled trip changed. Reload it and try again.");
		}
		if (route.PlanningServiceDirection is { } direction)
		{
			if ((direction != "Both" && input.Direction != direction) ||
				(tripId.HasValue && trip.Direction != input.Direction) ||
				(!tripId.HasValue && await trips.AnyAsync(item => item.RouteId == routeId
					&& item.AcademicYearId == academicYearId && item.Direction == input.Direction)))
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
		var crewChanged = trip.DriverStaffId != input.DriverStaffId || trip.AttendantStaffId != input.AttendantStaffId;
		if (tripId.HasValue && (trip.VehicleId != input.VehicleId || trip.Direction != input.Direction || input.SeatCapacity < trip.SeatCapacity))
		{
			var today = (await pricingModel.GetSchoolDateAsync(DateTime.UtcNow)).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
			await LazyServiceProvider.LazyGetRequiredService<TransportSeatingWriter>().EnsureTripCanChangeAsync(trip.Id, today);
		}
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
				{ [trip.Id] = stopRows }, activeStops, academicYearId);
		}

		if (tripId.HasValue)
		{
			var previous = await tripStops.GetListAsync(stop => stop.ScheduledTripId == trip.Id);
			await validator.ValidateLinkedRidersAsync(trip, previousDirection, stopRows, previous);
			await tripStops.DeleteManyAsync(previous);
			await CurrentUnitOfWork!.SaveChangesAsync();
			await trips.UpdateAsync(trip);
			if (crewChanged && trip.PublishedAt.HasValue)
			{
				var today = await pricingModel.GetSchoolDateAsync(DateTime.UtcNow);
				var attendance = LazyServiceProvider.LazyGetRequiredService<IRepository<TransportAttendanceRun, Guid>>();
				var run = await attendance.FindAsync(row => row.TenantId == trip.TenantId && row.AcademicYearId == academicYearId &&
					row.ScheduledTripId == trip.Id && row.ServiceDate == today && row.ClosedAt == null);
				if (run != null)
				{
					await LazyServiceProvider.LazyGetRequiredService<TransportAttendanceRosterAccess>().CaptureCrewAsync(run, trip);
					await attendance.UpdateAsync(run);
				}
			}
		}
		else
		{
			await trips.InsertAsync(trip);
		}

		await tripStops.InsertManyAsync(stopRows);
		await CurrentUnitOfWork!.SaveChangesAsync();
		return MapTrip(trip, stopRows);
	}

	[Authorize(EditPermission)]
	[UnitOfWork(isTransactional: true, isolationLevel: IsolationLevel.Serializable)]
	public virtual async Task DeleteDraftTripAsync(Guid routeId, Guid academicYearId, Guid tripId)
	{
		await dependencyLock.AcquireAsync();
		var route = await GetRouteAsync(routeId, academicYearId, nameof(DeleteDraftTripAsync), writing: true);
		var tenantId = CurrentTenant.Id;
		TransportScheduledTrip trip;
		using (LazyServiceProvider.LazyGetRequiredService<IDataFilter>().Disable<ISoftDelete>())
		{
			trip = await trips.FirstOrDefaultAsync(item => item.Id == tripId && item.TenantId == tenantId &&
				item.AcademicYearId == academicYearId && item.RouteId == route.Id)
				?? throw new EntityNotFoundException(typeof(TransportScheduledTrip), tripId);
			if (!route.IsManagedByPlanner || trip.PublishedAt.HasValue || trip.LegacyDirection != null)
				throw TransportScheduleValidator.Invalid("DraftTripDeletionOnly");
			if (trip.IsDeleted)
				return;
			if (!route.IsPlanningDraft || route.PublishedAt.HasValue)
				throw TransportScheduleValidator.Invalid("DraftTripDeletionOnly");

			await validator.EnsureTripHasNoRiderLinksAsync(trip);
		}

		var tripStopRows = await tripStops.GetListAsync(stop => stop.TenantId == tenantId && stop.ScheduledTripId == trip.Id);
		await tripStops.DeleteManyAsync(tripStopRows);
		await trips.DeleteAsync(trip);
		await CurrentUnitOfWork!.SaveChangesAsync();
	}

	public virtual async Task<IReadOnlyList<TransportRouteStopOptionDto>> GetStopOptionsAsync(Guid academicYearId, string? search)
	{
		await academicScope.EnsureAsync(academicYearId, nameof(GetStopOptionsAsync));
		var query = (await stops.GetQueryableAsync())
			.Where(stop => stop.AcademicYearId == academicYearId && stop.Status == TransportRecordStatus.Active);
		if (!string.IsNullOrWhiteSpace(search))
		{
			var term = search.Trim().ToLowerInvariant();
			query = query.Where(stop => stop.StopName.ToLower().Contains(term) || stop.Landmark.ToLower().Contains(term));
		}

		var matchingStops = await AsyncExecuter.ToListAsync(query.OrderBy(stop => stop.StopName).ThenBy(stop => stop.Id).Take(50));
		var sharedFares = matchingStops.Count > 0 && await AuthorizationService.IsGrantedAsync(TransportSharedStopPricing.ViewPermission)
				? await stopPricing.GetLatestSharedPricesAsync(academicYearId, matchingStops.Select(stop => stop.Id).ToArray())
				: [];
		return matchingStops.Select(stop =>
		{
			var fare = sharedFares.GetValueOrDefault(stop.Id);
			return new TransportRouteStopOptionDto(stop.Id, stop.StopName, stop.Latitude, stop.Longitude,
				stop.GetGooglePlaceId(), fare?.Amount, fare?.EffectiveFrom, fare != null);
		}).ToList();
	}

	[Authorize(EditPermission)]
	public virtual async Task<TransportStopSchoolOriginDto?> GetSchoolLocationAsync(Guid academicYearId)
	{
		await academicScope.EnsureAsync(academicYearId, nameof(GetSchoolLocationAsync));
		var pin = await endpointResolver.GetSchoolPinAsync(CurrentTenant.Id);
		return pin is null ? null : new TransportStopSchoolOriginDto(pin.Latitude, pin.Longitude);
	}

	private async Task<bool> IsFarePendingAsync(Guid routeId, Guid academicYearId)
	{
		var today = await pricingModel.GetSchoolDateAsync(DateTime.UtcNow);
		var current = await pricingModel.ResolveAsync(academicYearId, today);
		if (current == null)
			return true;

		if (current.Model == nameof(TransportPricingModelType.SchoolFixed))
			return !current.Amount.HasValue;

		var assignedStopIds = await GetActiveConfiguredStopsAsync(routeId, academicYearId);
		if (current.Model == nameof(TransportPricingModelType.DistanceBased))
		{
			var distances = await stopPricing.GetStopsWithDistanceAsync(academicYearId, routeId);
			return current.RatePerKm is not > 0 || !assignedStopIds.IsSubsetOf(distances);
		}

		var prices = await stopPricing.GetLatestPricesAsync(academicYearId, routeId, assignedStopIds, today);
		return assignedStopIds.Any(id => !prices.TryGetValue(id, out var price) || price.Amount == null);
	}

	private async Task<TransportRoute> GetRouteAsync(Guid routeId, Guid academicYearId, string operation, bool writing = false)
	{
		await academicScope.EnsureAsync(academicYearId, operation, writing);
		return await routes.FirstOrDefaultAsync(route => route.Id == routeId && route.AcademicYearId == academicYearId)
			?? throw new EntityNotFoundException(typeof(TransportRoute), routeId);
	}

	private async Task EnsureUniqueCodeAsync(Guid academicYearId, string code, Guid? exceptId)
	{
		var normalized = code.Trim().ToUpperInvariant();
		if (await routes.AnyAsync(route =>
			route.AcademicYearId == academicYearId && route.RouteCode == normalized && route.Id != exceptId))
		{
			throw new BusinessException(TransportErrorCodes.RouteAlreadyExists).WithData("RouteCode", normalized);
		}
	}

	private async Task<HashSet<Guid>> GetActiveConfiguredStopsAsync(Guid routeId, Guid academicYearId)
	{
		var stopQuery = await stops.GetQueryableAsync();
		var routeStopQuery = await routeStops.GetQueryableAsync();
		var configuredIds = await AsyncExecuter.ToListAsync(from link in routeStopQuery
			join stop in stopQuery on link.StopId equals stop.Id
			where link.RouteId == routeId && stop.AcademicYearId == academicYearId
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

	private static bool HasRequiredSchedules(string direction, List<TransportScheduledTrip> schedules) =>
		direction == "Both"
			? schedules.Count == 2 && schedules.Any(item => item.Direction == "Pickup")
				&& schedules.Any(item => item.Direction == "Drop")
			: schedules.Count == 1 && schedules[0].Direction == direction;

	private TransportScheduledTrip NewTrip(Guid routeId, Guid academicYearId, SaveTransportScheduledTripDto input)
	{
		var trip = new TransportScheduledTrip(GuidGenerator.Create(), CurrentTenant.Id, Guid.Empty, routeId, input.Name, input.Direction,
			[], null, null, null, null, null, null, false);
		trip.SetAcademicYear(academicYearId);
		return trip;
	}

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
