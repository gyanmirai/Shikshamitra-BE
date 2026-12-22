using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Transport.Notifications;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;

namespace ShikshaMitra.Transport;

[Authorize(ShikshaMitraSubModulePermissions.RouteManagement)]
[RemoteService(false)]
public class TransportRouteAppService(
	IRepository<TransportRoute, Guid> routeRepository,
	IRepository<TransportStop, Guid> stopRepository,
	IRepository<TransportRouteStop, Guid> routeStopRepository,
	IRepository<TransportScheduledTrip, Guid> scheduledTripRepository,
	IRepository<TransportScheduledTripStop, Guid> scheduledStopRepository,
	IRepository<TransportLegacyTripLink, Guid> legacyTripLinkRepository,
	IRepository<TransportMemberRouteAssignment, Guid> memberAssignmentRepository,
	IRepository<TransportVehicle, Guid> vehicleRepository,
	IRepository<TransportStaff, Guid> staffRepository,
	IRepository<TransportRouteAssignment, Guid> assignmentRepository,
	IRepository<Employee, Guid> employeeRepository,
	TransportAcademicScope academicScope,
	TransportRoutePricingScope pricingAccess,
	TransportRouteStopPricingReader pricingReader,
	TransportRouteStopPricingWriter pricingWriter,
	ITransportSettingsDependencyLock dependencyLock,
	TransportRouteEndpointResolver routeEndpointResolver
) : ApplicationService, ITransportRouteAppService
{
	private const string PricingView = ShikshaMitraSubmodulePermissions.Transport.Settings_FeeConfiguration.View;
	private const string PricingEdit = ShikshaMitraSubmodulePermissions.Transport.Settings_FeeConfiguration.Add;

	public async Task<PagedResultDto<TransportRouteDto>> GetListAsync(TransportRouteListRequestDto input)
	{
		input.AcademicYearId = await academicScope.ResolveYearIdAsync(input.AcademicYearId, input.AcademicMediumId);
		await EnsureCanUseYearAsync(input.AcademicYearId, nameof(GetListAsync));

		var query = await routeRepository.GetQueryableAsync();
		query = query.Where(route => route.AcademicYearId == input.AcademicYearId);

		if (!string.IsNullOrWhiteSpace(input.Search))
		{
			var search = input.Search.Trim().ToLowerInvariant();
			query = query.Where(route =>
				route.RouteName.ToLower().Contains(search) ||
				route.RouteCode.ToLower().Contains(search) ||
				route.StartPoint.ToLower().Contains(search) ||
				route.EndPoint.ToLower().Contains(search));
		}

		if (input.Status.HasValue)
		{
			query = query.Where(route => route.Status == input.Status.Value);
		}

		query = input.PublicationStatus switch
		{
			"Draft" => query.Where(route => route.IsPlanningDraft),
			"Published" => query.Where(route => route.PublishedAt != null),
			"Legacy" => query.Where(route => !route.IsPlanningDraft && route.PublishedAt == null),
			_ => query
		};

		var totalCount = await AsyncExecuter.CountAsync(query);
		var routes = await AsyncExecuter.ToListAsync(
			query
				.OrderBy(route => route.RouteName)
				.Skip(input.SkipCount)
				.Take(input.NormalizedPageSize));

		var routeStops = await GetRouteStopsForRoutesAsync(routes.Select(route => route.Id).ToList());
		var ids = routes.Select(route => route.Id).ToArray();
		var tripCounts = await GetTripCountsAsync(ids);
		var rows = routes.Select(route =>
		{
			var row = MapRoute(route, routeStops);
			row.ScheduledTripCount = tripCounts.GetValueOrDefault(route.Id);
			return row;
		}).ToList();
		return new PagedResultDto<TransportRouteDto>(totalCount, rows);
	}

	public async Task<TransportRouteDto> GetAsync(Guid routeId, Guid academicYearId)
	{
		await EnsureCanUseYearAsync(academicYearId, nameof(GetAsync));
		var route = await GetRouteForYearAsync(routeId, academicYearId);
		var stops = await GetStopsAsync(routeId, academicYearId);
		var dto = MapRoute(route, stops);
		if (dto.RouteEndpoints is { } endpoints)
		{
			dto.RouteEndpoints = await AddRouteMapPointsAsync(route, stops, endpoints);
		}
		dto.ScheduledTripCount = (await GetTripCountsAsync([route.Id])).GetValueOrDefault(route.Id);
		dto.VehicleAssignment = await GetVehicleAssignmentAsync(routeId, academicYearId);
		return dto;
	}

	private async Task<TransportRouteEndpointsDto> AddRouteMapPointsAsync(TransportRoute route,
		List<TransportRouteStopDto> stops, TransportRouteEndpointsDto endpoints)
	{
		var selected = new[] { endpoints.PickupStart, endpoints.PickupEnd, endpoints.DropStart, endpoints.DropEnd };
		var positions = stops.ToDictionary(stop => stop.StopId, stop => (stop.Latitude, stop.Longitude, stop.GooglePlaceId));
		var externalIds = selected.Where(point => point is { Source: "Stop", StopId: not null })
			.Select(point => point!.StopId!.Value).Where(id => !positions.ContainsKey(id)).Distinct().ToArray();
		if (externalIds.Length > 0)
		{
			var externalStops = await stopRepository.GetListAsync(stop => stop.TenantId == route.TenantId
				&& stop.AcademicYearId == route.AcademicYearId && Enumerable.Contains(externalIds, stop.Id));
			foreach (var stop in externalStops)
			{
				positions[stop.Id] = (stop.Latitude, stop.Longitude, stop.GetGooglePlaceId());
			}
		}

		// This gate is returned only as an endpoint of this accessible route.
		var gate = route.TenantId.HasValue && selected.Any(point => point?.Source == "School")
			? await routeEndpointResolver.GetSchoolPinAsync(route.TenantId)
			: null;
		return new TransportRouteEndpointsDto(
			WithPosition(endpoints.PickupStart), WithPosition(endpoints.PickupEnd),
			WithPosition(endpoints.DropStart), WithPosition(endpoints.DropEnd));

		TransportRouteEndpointDto? WithPosition(TransportRouteEndpointDto? point) => point switch
		{
			{ Source: "School" } when gate is not null => point with { Latitude = gate.Latitude, Longitude = gate.Longitude },
			{ Source: "Stop", StopId: { } id } when positions.TryGetValue(id, out var location) => point with
			{
				Latitude = location.Latitude, Longitude = location.Longitude, PlaceId = location.GooglePlaceId
			},
			_ => point
		};
	}

	[UnitOfWork(isTransactional: true)]
	public virtual async Task<TransportRouteDto> CreateAsync(Guid academicYearId, CreateUpdateTransportRouteDto input)
	{
		await EnsureCanUseYearAsync(academicYearId, nameof(CreateAsync), writing: true);
		ValidateRouteInput(input);
		await dependencyLock.AcquireAsync();
		await EnsureRouteCodeIsUniqueAsync(academicYearId, input.RouteCode);

		var route = new TransportRoute(
			GuidGenerator.Create(),
			CurrentTenant.Id,
			Guid.Empty,
			input.RouteName,
			input.RouteCode,
			input.RouteType,
			input.Distance,
			input.Duration,
			input.Description,
			input.StartPoint,
			input.EndPoint,
			input.PickupSchedule?.StartTime,
			input.PickupSchedule?.EndTime,
			input.DropoffSchedule?.StartTime,
			input.DropoffSchedule?.EndTime);
		route.SetAcademicYear(academicYearId);

		await routeRepository.InsertAsync(route, autoSave: true);
		await LazyServiceProvider.LazyGetRequiredService<TransportWorkflowNotificationCapture>().CaptureAsync(TransportNotificationEventKeys.RouteCreated, route.Id);
		return MapRoute(route, new List<TransportRouteStopDto>());
	}

	[UnitOfWork(isTransactional: true)]
	public virtual async Task<TransportRouteDto> UpdateAsync(Guid routeId, Guid academicYearId, CreateUpdateTransportRouteDto input)
	{
		await EnsureCanUseYearAsync(academicYearId, nameof(UpdateAsync), writing: true);
		ValidateRouteInput(input);
		await dependencyLock.AcquireAsync();

		var route = await GetRouteForYearAsync(routeId, academicYearId);
		if (!string.Equals(route.RouteCode, input.RouteCode?.Trim(), StringComparison.OrdinalIgnoreCase))
			await EnsureRouteCodeIsUniqueAsync(academicYearId, input.RouteCode, routeId);

		route.UpdateDetails(
			input.RouteName,
			input.RouteCode,
			input.RouteType,
			input.Distance,
			input.Duration,
			input.Description,
			input.StartPoint,
			input.EndPoint,
			input.PickupSchedule?.StartTime,
			input.PickupSchedule?.EndTime,
			input.DropoffSchedule?.StartTime,
			input.DropoffSchedule?.EndTime);

		await routeRepository.UpdateAsync(route, autoSave: true);
		return MapRoute(route, await GetStopsAsync(routeId, academicYearId));
	}

	public async Task<List<TransportRouteStopDto>> GetStopsAsync(Guid routeId, Guid academicYearId)
	{
		await EnsureCanUseYearAsync(academicYearId, nameof(GetStopsAsync));
		await GetRouteForYearAsync(routeId, academicYearId);

		var routeStopQuery = await routeStopRepository.GetQueryableAsync();
		var stopQuery = await stopRepository.GetQueryableAsync();

		var rows = await AsyncExecuter.ToListAsync(
			from routeStop in routeStopQuery
			join stop in stopQuery on routeStop.StopId equals stop.Id
			where routeStop.RouteId == routeId && stop.AcademicYearId == academicYearId
			orderby routeStop.StopSequence
			select new { RouteStop = routeStop, Stop = stop });

		var result = rows.Select(row => MapRouteStop(row.RouteStop, row.Stop)).ToList();
		if (result.Count > 0 && await AuthorizationService.IsGrantedAsync(PricingView))
		{
			var prices = await pricingReader.GetLatestPricesAsync(academicYearId, routeId,
				result.Select(stop => stop.StopId).ToArray());
			foreach (var stop in result)
			{
				if (!prices.TryGetValue(stop.StopId, out var price))
					continue;

				stop.StopFare = price.Amount;
				stop.StopFareEffectiveFrom = price.EffectiveFrom;
				stop.SharedStopFare = price.IsSharedStopFare;
			}
		}

		return result;
	}

	[UnitOfWork(isTransactional: true)]
	public virtual async Task<List<TransportRouteStopDto>> AssignStopsAsync(Guid routeId, Guid academicYearId, AssignTransportRouteStopsDto input)
	{
		await EnsureCanUseYearAsync(academicYearId, nameof(AssignStopsAsync), writing: true);
		await dependencyLock.AcquireAsync();
		var route = await GetRouteForYearAsync(routeId, academicYearId);
		var hasPricing = input.Stops.Any(stop => stop.Pricing != null);
		if (route.IsPlanningDraft || route.PublishedAt.HasValue || hasPricing)
		{
			await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.Transport.RouteManagement.Add);
		}
		ValidateRouteStops(input, route.IsPlanningDraft);

		var stopIds = input.Stops.Select(stop => stop.StopId).Distinct().ToList();
		var stops = await stopRepository.GetListAsync(stop =>
			stop.AcademicYearId == academicYearId &&
			stopIds.Contains(stop.Id));

		if (stops.Count != stopIds.Count)
		{
			throw new BusinessException(TransportErrorCodes.RouteStopInvalid)
				.WithData("RouteId", routeId);
		}

		if (hasPricing)
		{
			await AuthorizationService.CheckAsync(PricingView);
			await AuthorizationService.CheckAsync(PricingEdit);
			await pricingWriter.SaveStopPricesAsync(academicYearId, routeId, input.Stops);
		}

		var existing = await routeStopRepository.GetListAsync(routeStop => routeStop.RouteId == routeId);
		var removedStopIds = existing.Where(stop => !stopIds.Contains(stop.StopId)).Select(stop => stop.StopId).ToArray();
		if (removedStopIds.Length > 0)
		{
			var protectedTrips = (await scheduledTripRepository.GetQueryableAsync())
				.Where(trip => trip.RouteId == routeId && trip.AcademicYearId == academicYearId);
			if (route.IsPlanningDraft)
			{
				var links = await legacyTripLinkRepository.GetQueryableAsync();
				protectedTrips = protectedTrips.Where(trip => trip.PublishedAt != null || trip.LegacyDirection != null
					|| links.Any(link => link.AcademicYearId == academicYearId && link.ScheduledTripId == trip.Id));
			}

			var scheduledStops = await scheduledStopRepository.GetQueryableAsync();
			var protectedStopReferences = from stop in scheduledStops
				join trip in protectedTrips on stop.ScheduledTripId equals trip.Id
				where Enumerable.Contains(removedStopIds, stop.StopId)
				select stop.Id;
			var today = (await LazyServiceProvider.LazyGetRequiredService<TransportPricingModelReader>().GetSchoolDateAsync(Clock.Now))
				.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
			if (await AsyncExecuter.AnyAsync(protectedStopReferences)
				|| await memberAssignmentRepository.AnyAsync(assignment => assignment.RouteId == routeId
					&& assignment.AcademicYearId == academicYearId
					&& (assignment.EffectiveTo == null || assignment.EffectiveTo > today)
					&& (Enumerable.Contains(removedStopIds, assignment.StopId) ||
						assignment.PickupStopId.HasValue && Enumerable.Contains(removedStopIds, assignment.PickupStopId.Value) ||
						assignment.DropStopId.HasValue && Enumerable.Contains(removedStopIds, assignment.DropStopId.Value))))
			{
				throw new BusinessException(TransportErrorCodes.RouteStopInvalid).WithData("Reason", "StopInUse");
			}
		}

		if (route.IsPlanningDraft)
		{
			// Use the route's concurrency stamp to guard against publishing while its stops are being replaced.
			await routeRepository.UpdateAsync(route);
		}

		foreach (var routeStop in existing)
		{
			await routeStopRepository.DeleteAsync(routeStop, autoSave: false);
		}
		await CurrentUnitOfWork!.SaveChangesAsync();

		var addedLinks = new List<Guid>();
		var existingStopIds = existing.Select(x => x.StopId).ToHashSet();
		foreach (var inputStop in input.Stops.OrderBy(stop => stop.Order))
		{
			var linkId = GuidGenerator.Create();
			if (!existingStopIds.Contains(inputStop.StopId)) addedLinks.Add(linkId);
			await routeStopRepository.InsertAsync(
				new TransportRouteStop(
					linkId,
					CurrentTenant.Id,
					routeId,
					inputStop.StopId,
					inputStop.Order,
					inputStop.ExpectedArrivalTime,
					inputStop.ExpectedDepartureTime,
					inputStop.DistanceFromPrevious),
				autoSave: false);
		}

		await CurrentUnitOfWork!.SaveChangesAsync();
		await LazyServiceProvider.LazyGetRequiredService<TransportWorkflowNotificationCapture>().CaptureRouteStopsAsync(routeId, addedLinks);
		return await GetStopsAsync(routeId, academicYearId);
	}

	[Authorize(PricingView)]
	public virtual async Task<TransportRouteStopDistanceDto?> GetPricingDistanceAsync(Guid routeId, Guid academicYearId,
		Guid stopId)
	{
		await pricingAccess.EnsureScopeAsync(academicYearId, nameof(GetPricingDistanceAsync));
		await pricingAccess.EnsureAssignedStopAsync(academicYearId, routeId, stopId);
		var distance = await pricingReader.GetDistanceAsync(academicYearId, routeId, stopId);
		return distance == null ? null : new TransportRouteStopDistanceDto(distance.DistanceKm, distance.Source.ToString());
	}

	[Authorize(PricingView)]
	[Authorize(PricingEdit)]
	[UnitOfWork(isTransactional: true)]
	public virtual Task<TransportRouteStopDistanceDto> SavePricingDistanceAsync(Guid routeId, Guid academicYearId,
		Guid stopId, TransportRouteStopDistanceInputDto input) =>
		pricingWriter.SaveDistanceAsync(routeId, academicYearId, stopId, input);

	[UnitOfWork(isTransactional: true)]
	public virtual async Task<TransportRouteDto> ChangeStatusAsync(Guid routeId, Guid academicYearId, ChangeTransportStatusDto input)
	{
		await EnsureCanUseYearAsync(academicYearId, nameof(ChangeStatusAsync), writing: true);
		await dependencyLock.AcquireAsync();
		var route = await GetRouteForYearAsync(routeId, academicYearId);
		if (input.Status == TransportRecordStatus.Active && route.IsManagedByPlanner && route.Status != TransportRecordStatus.Active)
		{
			throw new BusinessException(TransportErrorCodes.RoutePublishRequired);
		}
		if (input.Status != TransportRecordStatus.Active)
		{
			var seatAllocations = LazyServiceProvider.LazyGetRequiredService<IRepository<TransportSeatAllocation, Guid>>();
			var timingRepository = LazyServiceProvider.LazyGetRequiredService<IRepository<TransportScheduledTrip, Guid>>();
			var timingIds = (await timingRepository.GetListAsync(trip => trip.RouteId == routeId && trip.AcademicYearId == academicYearId)).Select(trip => trip.Id).ToArray();
			var today = DateTime.UtcNow.Date;
			if (await seatAllocations.AnyAsync(seat => Enumerable.Contains(timingIds, seat.ScheduledTripId) && (seat.EffectiveTo == null || seat.EffectiveTo > today)))
				throw new BusinessException(TransportErrorCodes.SeatAllocationInUse);
			await CloseCurrentAssignmentAsync(routeId, academicYearId, input.Remarks ?? "Route deactivated");
		}
		route.ChangeStatus(input.Status);
		await routeRepository.UpdateAsync(route, autoSave: true);
		return MapRoute(route, await GetStopsAsync(routeId, academicYearId));
	}

	public async Task<TransportRouteAssignmentDto?> GetVehicleAssignmentAsync(Guid routeId, Guid academicYearId)
	{
		await EnsureCanUseYearAsync(academicYearId, nameof(GetVehicleAssignmentAsync));
		await GetRouteForYearAsync(routeId, academicYearId);
		var assignment = await FindCurrentAssignmentForRouteAsync(routeId, academicYearId);
		return assignment == null ? null : (await MapAssignmentsAsync([assignment])).Single();
	}

	[UnitOfWork(isTransactional: true)]
	public virtual async Task<TransportRouteAssignmentDto> AssignVehicleAsync(Guid routeId, Guid academicYearId, AssignTransportRouteVehicleDto input)
	{
		await EnsureCanUseYearAsync(academicYearId, nameof(AssignVehicleAsync), writing: true);
		await dependencyLock.AcquireAsync();
		ValidateAssignmentInput(input);
		var route = await GetRouteForYearAsync(routeId, academicYearId);
		if (route.Status != TransportRecordStatus.Active)
		{
			throw new BusinessException(TransportErrorCodes.RouteAssignmentInvalid).WithData("RouteId", routeId);
		}

		var vehicle = await GetVehicleForYearAsync(input.VehicleId, academicYearId);
		if (vehicle.Status != TransportVehicleStatus.Active)
		{
			throw new BusinessException(TransportErrorCodes.RouteAssignmentInvalid).WithData("VehicleId", input.VehicleId);
		}

		var driver = await GetStaffForAssignmentAsync(input.DriverStaffId, academicYearId, TransportStaffRole.Driver);
		TransportStaff? conductor = null;
		if (input.ConductorStaffId.HasValue)
		{
			conductor = await GetStaffForAssignmentAsync(input.ConductorStaffId.Value, academicYearId, TransportStaffRole.Conductor);
		}

		await EnsureAssignmentResourcesAreAvailableAsync(routeId, academicYearId, vehicle, driver, conductor);
		await CloseCurrentAssignmentAsync(routeId, academicYearId, "Reassigned");

		var assignment = new TransportRouteAssignment(
			GuidGenerator.Create(),
			CurrentTenant.Id,
			Guid.Empty,
			routeId,
			input.VehicleId,
			driver.Id,
			conductor?.Id,
			input.EffectiveFrom ?? DateTime.UtcNow,
			input.Remarks);
		assignment.SetAcademicYear(academicYearId);

		await assignmentRepository.InsertAsync(assignment, autoSave: true);
		await LazyServiceProvider.LazyGetRequiredService<TransportStaffNotificationCapture>().CaptureAssignmentAsync(assignment.Id);
		return (await MapAssignmentsAsync([assignment])).Single();
	}

	[UnitOfWork(isTransactional: true)]
	public virtual async Task DeleteVehicleAssignmentAsync(Guid routeId, Guid academicYearId)
	{
		await EnsureCanUseYearAsync(academicYearId, nameof(DeleteVehicleAssignmentAsync), writing: true);
		await dependencyLock.AcquireAsync();
		await GetRouteForYearAsync(routeId, academicYearId);
		await CloseCurrentAssignmentAsync(routeId, academicYearId, "Unassigned");
		await CurrentUnitOfWork!.SaveChangesAsync();
	}

	public async Task<PagedResultDto<TransportVehicleHistoryRowDto>> GetVehicleHistoryAsync(Guid routeId, TransportVehicleMaintenanceListRequestDto input)
	{
		input.AcademicYearId = await academicScope.ResolveYearIdAsync(input.AcademicYearId, input.AcademicMediumId);
		await EnsureCanUseYearAsync(input.AcademicYearId, nameof(GetVehicleHistoryAsync));
		await GetRouteForYearAsync(routeId, input.AcademicYearId);
		return await GetRouteAssignmentHistoryAsync(routeId, input);
	}

	public async Task<PagedResultDto<TransportVehicleHistoryRowDto>> GetDriverConductorHistoryAsync(Guid routeId, TransportVehicleMaintenanceListRequestDto input)
	{
		input.AcademicYearId = await academicScope.ResolveYearIdAsync(input.AcademicYearId, input.AcademicMediumId);
		await EnsureCanUseYearAsync(input.AcademicYearId, nameof(GetDriverConductorHistoryAsync));
		await GetRouteForYearAsync(routeId, input.AcademicYearId);
		return await GetRouteAssignmentHistoryAsync(routeId, input);
	}

	private async Task<TransportRoute> GetRouteForYearAsync(Guid routeId, Guid academicYearId)
	{
		var route = await routeRepository.FindAsync(routeId);
		if (route == null || route.AcademicYearId != academicYearId)
		{
			throw new EntityNotFoundException(typeof(TransportRoute), routeId);
		}

		return route;
	}

	private async Task<TransportVehicle> GetVehicleForYearAsync(Guid vehicleId, Guid academicYearId)
	{
		var vehicle = await vehicleRepository.FindAsync(vehicleId);
		if (vehicle == null || vehicle.AcademicYearId != academicYearId)
		{
			throw new EntityNotFoundException(typeof(TransportVehicle), vehicleId);
		}

		return vehicle;
	}

	private async Task<TransportStaff> GetStaffForAssignmentAsync(Guid staffId, Guid academicYearId, TransportStaffRole role)
	{
		var staff = await staffRepository.FindAsync(staffId);
		if (staff == null || staff.AcademicYearId != academicYearId)
		{
			throw new EntityNotFoundException(typeof(TransportStaff), staffId);
		}

		if (staff.Role != role || staff.Status != TransportStaffStatus.Active)
		{
			throw new BusinessException(TransportErrorCodes.RouteAssignmentInvalid)
				.WithData("StaffId", staffId)
				.WithData("Role", role.ToString());
		}

		return staff;
	}

	private Task EnsureCanUseYearAsync(Guid academicYearId, string operation, bool writing = false) =>
		academicScope.EnsureAsync(academicYearId, operation, writing);

	private async Task<TransportRouteAssignment?> FindCurrentAssignmentForRouteAsync(Guid routeId, Guid academicYearId)
	{
		var query = await assignmentRepository.GetQueryableAsync();
		return await AsyncExecuter.FirstOrDefaultAsync(query.Where(assignment =>
			assignment.AcademicYearId == academicYearId &&
			assignment.RouteId == routeId &&
			assignment.EffectiveTo == null));
	}

	private async Task CloseCurrentAssignmentAsync(Guid routeId, Guid academicYearId, string? remarks)
	{
		var existing = await FindCurrentAssignmentForRouteAsync(routeId, academicYearId);
		if (existing == null)
		{
			return;
		}

		existing.Close(DateTime.UtcNow, remarks);
		await assignmentRepository.UpdateAsync(existing, autoSave: false);
	}

	private async Task EnsureAssignmentResourcesAreAvailableAsync(
		Guid routeId,
		Guid academicYearId,
		TransportVehicle vehicle,
		TransportStaff driver,
		TransportStaff? conductor)
	{
		if (conductor?.EmployeeId == driver.EmployeeId)
		{
			throw new BusinessException(TransportErrorCodes.RouteAssignmentConflict)
				.WithData("StaffId", driver.Id);
		}

		var employeeIds = new[] { driver.EmployeeId, conductor?.EmployeeId ?? Guid.Empty };
		var staffQuery = await staffRepository.GetQueryableAsync();
		var staffIds = await AsyncExecuter.ToListAsync(staffQuery.Where(staff =>
			staff.AcademicYearId == academicYearId && employeeIds.Contains(staff.EmployeeId)).Select(staff => staff.Id));
		var vehicleQuery = await vehicleRepository.GetQueryableAsync();
		var registration = vehicle.RegistrationNo.Trim().ToUpperInvariant();
		var vehicleIds = await AsyncExecuter.ToListAsync(vehicleQuery.Where(candidate =>
			candidate.AcademicYearId == academicYearId && candidate.RegistrationNo.Trim().ToUpper() == registration).Select(candidate => candidate.Id));

		var query = await assignmentRepository.GetQueryableAsync();
		var conflicts = await AsyncExecuter.ToListAsync(query.Where(assignment =>
			assignment.AcademicYearId == academicYearId &&
			assignment.RouteId != routeId &&
			assignment.EffectiveTo == null &&
			(vehicleIds.Contains(assignment.VehicleId) ||
				staffIds.Contains(assignment.DriverStaffId) ||
				(assignment.ConductorStaffId.HasValue && staffIds.Contains(assignment.ConductorStaffId.Value)))));

		if (conflicts.Count > 0)
		{
			throw new BusinessException(TransportErrorCodes.RouteAssignmentConflict)
				.WithData("RouteId", conflicts[0].RouteId)
				.WithData("VehicleId", vehicle.Id);
		}
	}

	private async Task<PagedResultDto<TransportVehicleHistoryRowDto>> GetRouteAssignmentHistoryAsync(Guid routeId, TransportVehicleMaintenanceListRequestDto input)
	{
		var query = await assignmentRepository.GetQueryableAsync();
		query = query.Where(assignment =>
			assignment.AcademicYearId == input.AcademicYearId &&
			assignment.RouteId == routeId);

		var totalCount = await AsyncExecuter.CountAsync(query);
		var assignments = await AsyncExecuter.ToListAsync(
			query
				.OrderByDescending(assignment => assignment.EffectiveFrom)
				.Skip(input.SkipCount)
				.Take(input.NormalizedPageSize));

		return new PagedResultDto<TransportVehicleHistoryRowDto>(
			totalCount,
			(await MapAssignmentsAsync(assignments)).Select(ToHistoryRow).ToList());
	}

	private async Task EnsureRouteCodeIsUniqueAsync(Guid academicYearId, string routeCode, Guid? excludingRouteId = null)
	{
		var normalized = NormalizeRouteCode(routeCode);
		var routes = await routeRepository.GetListAsync(route =>
			route.AcademicYearId == academicYearId &&
			(!excludingRouteId.HasValue || route.Id != excludingRouteId.Value));

		if (routes.Any(route => NormalizeRouteCode(route.RouteCode) == normalized))
		{
			throw new BusinessException(TransportErrorCodes.RouteAlreadyExists)
				.WithData("RouteCode", normalized)
				.WithData("AcademicYearId", academicYearId);
		}
	}

	private async Task<IReadOnlyDictionary<Guid, List<TransportRouteStopDto>>> GetRouteStopsForRoutesAsync(List<Guid> routeIds)
	{
		if (routeIds.Count == 0)
		{
			return new Dictionary<Guid, List<TransportRouteStopDto>>();
		}

		var routeStopQuery = await routeStopRepository.GetQueryableAsync();
		var stopQuery = await stopRepository.GetQueryableAsync();
		var rows = await AsyncExecuter.ToListAsync(
			from routeStop in routeStopQuery
			join stop in stopQuery on routeStop.StopId equals stop.Id
			where routeIds.Contains(routeStop.RouteId)
			orderby routeStop.StopSequence
			select new { routeStop.RouteId, RouteStop = routeStop, Stop = stop });

		return rows
			.GroupBy(row => row.RouteId)
			.ToDictionary(
				group => group.Key,
				group => group.Select(row => MapRouteStop(row.RouteStop, row.Stop)).ToList());
	}

	private static void ValidateRouteInput(CreateUpdateTransportRouteDto input)
	{
		if (string.IsNullOrWhiteSpace(input.RouteName))
		{
			throw new UserFriendlyException("Route name is required.");
		}

		if (string.IsNullOrWhiteSpace(input.RouteCode))
		{
			throw new UserFriendlyException("Route code is required.");
		}

		if (string.IsNullOrWhiteSpace(input.RouteType))
		{
			throw new UserFriendlyException("Route type is required.");
		}

		if (string.IsNullOrWhiteSpace(input.StartPoint))
		{
			throw new UserFriendlyException("Start point is required.");
		}

		if (string.IsNullOrWhiteSpace(input.EndPoint))
		{
			throw new UserFriendlyException("End point is required.");
		}

		if (input.Distance < 0)
		{
			throw new UserFriendlyException("Distance cannot be negative.");
		}
	}

	private async Task<Dictionary<Guid, int>> GetTripCountsAsync(Guid[] routeIds)
	{
		if (routeIds.Length == 0)
		{
			return [];
		}

		var query = await scheduledTripRepository.GetQueryableAsync();
		var counts = await AsyncExecuter.ToListAsync(query.Where(trip => Enumerable.Contains(routeIds, trip.RouteId))
			.GroupBy(trip => trip.RouteId).Select(group => new { RouteId = group.Key, Count = group.Count() }));
		return counts.ToDictionary(item => item.RouteId, item => item.Count);
	}

	private static void ValidateRouteStops(AssignTransportRouteStopsDto input, bool allowEmpty)
	{
		if (!allowEmpty && input.Stops.Count == 0)
		{
			throw new BusinessException(TransportErrorCodes.RouteStopInvalid);
		}

		if (input.Stops.Select(stop => stop.StopId).Distinct().Count() != input.Stops.Count
			|| input.Stops.Select(stop => stop.Order).Distinct().Count() != input.Stops.Count)
		{
			throw new BusinessException(TransportErrorCodes.RouteStopInvalid);
		}

		if (input.Stops.Any(stop => stop.StopId == Guid.Empty || stop.Order <= 0))
		{
			throw new BusinessException(TransportErrorCodes.RouteStopInvalid);
		}
	}

	private static void ValidateAssignmentInput(AssignTransportRouteVehicleDto input)
	{
		if (input.VehicleId == Guid.Empty)
		{
			throw new UserFriendlyException("Vehicle is required.");
		}

		if (input.DriverStaffId == Guid.Empty)
		{
			throw new UserFriendlyException("Driver is required.");
		}

		if (input.ConductorStaffId == Guid.Empty)
		{
			input.ConductorStaffId = null;
		}
	}

	private async Task<List<TransportRouteAssignmentDto>> MapAssignmentsAsync(List<TransportRouteAssignment> assignments)
	{
		if (assignments.Count == 0)
		{
			return new List<TransportRouteAssignmentDto>();
		}

		var routeIds = assignments.Select(x => x.RouteId).Distinct().ToList();
		var vehicleIds = assignments.Select(x => x.VehicleId).Distinct().ToList();
		var staffIds = assignments
			.SelectMany(x => new[] { x.DriverStaffId, x.ConductorStaffId ?? Guid.Empty })
			.Where(id => id != Guid.Empty)
			.Distinct()
			.ToList();

		var routes = (await routeRepository.GetListAsync(x => routeIds.Contains(x.Id))).ToDictionary(x => x.Id);
		var vehicles = (await vehicleRepository.GetListAsync(x => vehicleIds.Contains(x.Id))).ToDictionary(x => x.Id);
		var staff = (await staffRepository.GetListAsync(x => staffIds.Contains(x.Id))).ToDictionary(x => x.Id);
		var employeeIds = staff.Values.Select(x => x.EmployeeId).Distinct().ToList();
		var employees = (await employeeRepository.GetListAsync(x => employeeIds.Contains(x.Id))).ToDictionary(x => x.Id);

		return assignments.Select(assignment =>
		{
			routes.TryGetValue(assignment.RouteId, out var route);
			vehicles.TryGetValue(assignment.VehicleId, out var vehicle);
			staff.TryGetValue(assignment.DriverStaffId, out var driverStaff);
			Employee? driverEmployee = null;
			if (driverStaff != null)
			{
				employees.TryGetValue(driverStaff.EmployeeId, out driverEmployee);
			}

			TransportStaff? conductorStaff = null;
			Employee? conductorEmployee = null;
			if (assignment.ConductorStaffId.HasValue)
			{
				staff.TryGetValue(assignment.ConductorStaffId.Value, out conductorStaff);
				if (conductorStaff != null)
				{
					employees.TryGetValue(conductorStaff.EmployeeId, out conductorEmployee);
				}
			}

			return new TransportRouteAssignmentDto
			{
				Id = assignment.Id,
				AcademicYearId = assignment.AcademicYearId ?? Guid.Empty,
				AcademicMediumId = assignment.AcademicMediumId,
				RouteId = assignment.RouteId,
				RouteName = route?.RouteName ?? string.Empty,
				RouteCode = route?.RouteCode ?? string.Empty,
				VehicleId = assignment.VehicleId,
				VehicleName = vehicle?.VehicleName ?? vehicle?.VehicleNo ?? vehicle?.RegistrationNo ?? string.Empty,
				VehicleRegistrationNo = vehicle?.RegistrationNo ?? string.Empty,
				DriverStaffId = assignment.DriverStaffId,
				DriverEmployeeId = driverStaff?.EmployeeId ?? Guid.Empty,
				DriverName = driverEmployee == null ? string.Empty : GetEmployeeName(driverEmployee),
				DriverEmployeeCode = driverEmployee?.EmployeeCode ?? string.Empty,
				ConductorStaffId = assignment.ConductorStaffId,
				ConductorEmployeeId = conductorStaff?.EmployeeId,
				ConductorName = conductorEmployee == null ? null : GetEmployeeName(conductorEmployee),
				ConductorEmployeeCode = conductorEmployee?.EmployeeCode,
				EffectiveFrom = assignment.EffectiveFrom,
				EffectiveTo = assignment.EffectiveTo,
				IsCurrent = assignment.EffectiveTo == null,
				Remarks = assignment.Remarks,
				CreationTime = assignment.CreationTime,
				CreatorId = assignment.CreatorId,
				LastModificationTime = assignment.LastModificationTime,
				LastModifierId = assignment.LastModifierId
			};
		}).ToList();
	}

	private static TransportVehicleHistoryRowDto ToHistoryRow(TransportRouteAssignmentDto assignment) => new()
	{
		Id = assignment.Id,
		Name = assignment.RouteName,
		RouteId = assignment.RouteId,
		RouteName = assignment.RouteName,
		RouteCode = assignment.RouteCode,
		VehicleId = assignment.VehicleId,
		VehicleName = assignment.VehicleName,
		VehicleRegistrationNo = assignment.VehicleRegistrationNo,
		DriverStaffId = assignment.DriverStaffId,
		DriverName = assignment.DriverName,
		ConductorStaffId = assignment.ConductorStaffId,
		ConductorName = assignment.ConductorName,
		EffectiveFrom = assignment.EffectiveFrom,
		EffectiveTo = assignment.EffectiveTo,
		IsCurrent = assignment.IsCurrent
	};

	private static string GetEmployeeName(Employee employee)
	{
		var name = employee.EmployeeName;
		return string.IsNullOrWhiteSpace(name) ? employee.EmployeeCode : name;
	}

	private static TransportRouteDto MapRoute(
		TransportRoute route,
		IReadOnlyDictionary<Guid, List<TransportRouteStopDto>> routeStops)
	{
		routeStops.TryGetValue(route.Id, out var stops);
		return MapRoute(route, stops ?? new List<TransportRouteStopDto>());
	}

	private static TransportRouteDto MapRoute(TransportRoute route, List<TransportRouteStopDto> stops)
	{
		var endpoints = route.GetPlanningEndpoints();
		return new TransportRouteDto
		{
			Id = route.Id,
			AcademicYearId = route.AcademicYearId ?? Guid.Empty,
			AcademicMediumId = route.AcademicMediumId,
			RouteName = route.RouteName,
			RouteCode = route.RouteCode,
			RouteType = route.RouteType,
			Distance = route.Distance,
			Duration = route.Duration,
			Description = route.Description,
			StartPoint = route.StartPoint,
			EndPoint = route.EndPoint,
			RouteEndpoints = endpoints is not null
				? new TransportRouteEndpointsDto(MapEndpoint(endpoints.PickupStart), MapEndpoint(endpoints.PickupEnd),
					MapEndpoint(endpoints.DropStart), MapEndpoint(endpoints.DropEnd))
				: null,
			PickupSchedule = new TransportScheduleDto
			{
				StartTime = route.PickupStartTime,
				EndTime = route.PickupEndTime
			},
			DropoffSchedule = new TransportScheduleDto
			{
				StartTime = route.DropoffStartTime,
				EndTime = route.DropoffEndTime
			},
			Status = route.Status,
			PublicationStatus = route.PublicationStatus,
			ServiceDirection = route.PlanningServiceDirection ?? TransportRouteEndpointResolver.GetSavedDirection(endpoints),
			Stops = stops.Count,
			Capacity = 0,
			Students = 0,
			StopData = stops,
			CreationTime = route.CreationTime,
			CreatorId = route.CreatorId,
			LastModificationTime = route.LastModificationTime,
			LastModifierId = route.LastModifierId
		};
	}

	private static TransportRouteEndpointDto? MapEndpoint(TransportRouteEndpoint? endpoint) =>
		endpoint is null ? null : new TransportRouteEndpointDto
		{
			Source = endpoint.Source,
			Label = endpoint.Label,
			StopId = endpoint.StopId,
			PlaceId = endpoint.PlaceId
		};

	private static TransportRouteStopDto MapRouteStop(TransportRouteStop routeStop, TransportStop stop)
	{
		return new TransportRouteStopDto
		{
			Id = routeStop.Id,
			StopId = routeStop.StopId,
			StopName = stop.StopName,
			Latitude = stop.Latitude,
			Longitude = stop.Longitude,
			GooglePlaceId = stop.GetGooglePlaceId(),
			Order = routeStop.StopSequence,
			ExpectedArrivalTime = routeStop.ExpectedArrivalTime,
			ExpectedDepartureTime = routeStop.ExpectedDepartureTime,
			DistanceFromPrevious = routeStop.DistanceFromPrevious,
			CreationTime = routeStop.CreationTime,
			CreatorId = routeStop.CreatorId,
			LastModificationTime = routeStop.LastModificationTime,
			LastModifierId = routeStop.LastModifierId
		};
	}

	private static string NormalizeRouteCode(string routeCode)
	{
		return routeCode.Trim().ToUpper(CultureInfo.InvariantCulture);
	}
}
