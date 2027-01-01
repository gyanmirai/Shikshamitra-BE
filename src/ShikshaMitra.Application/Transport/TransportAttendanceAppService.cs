using System;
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

[Authorize(ShikshaMitraSubmodulePermissions.Transport.Attendance.View)]
[RemoteService(false)]
public class TransportAttendanceAppService(
	IRepository<TransportAttendanceRun, Guid> runs,
	IRepository<TransportScheduledTrip, Guid> trips,
	ITransportSettingsDependencyLock dependencyLock,
	TransportAcademicScope academicScope,
	TransportAttendanceRosterAccess rosterAccess,
	NotificationSchoolTimeZone timeZones,
	TransportAttendancePlanningReader planning) : ApplicationService, ITransportAttendanceAppService
{
	private const string Write = ShikshaMitraSubmodulePermissions.Transport.Attendance.Add;

	public virtual Task<Guid[]> GetYearsAsync() => rosterAccess.GetYearsAsync(
		CurrentTenant.Id ?? throw new AbpAuthorizationException(), CurrentUser.Id ?? throw new AbpAuthorizationException());

	public virtual async Task<TransportAttendanceDayDto> GetDayAsync(TransportAttendanceScope input)
	{
		var day = await ResolveDayAsync(input);
		if (!day.InYear)
			return new(day.Date, day.Today, day.TimeZone, []);

		var query = day.VisibleRuns;
		var savedTrips = await AsyncExecuter.ToListAsync(query.Select(run => new TransportAttendanceTripDto(
			run.ScheduledTripId, run.RouteName, run.TripName, run.Direction, run.Vehicle, run.StartTime, run.EndTime,
			run.ClosedAt.HasValue ? "Completed" : "InProgress")));
		var result = savedTrips.ToDictionary(trip => trip.ScheduledTripId);
		if (day.Date == day.Today)
		{
			var plans = await planning.GetPlansAsync(input.AcademicYearId, day.Date, day.UpcomingTrips);
			var upcoming = await AsyncExecuter.ToListAsync(plans.Select(plan => new TransportAttendanceTripDto(
				plan.Trip.Id, plan.Route.RouteName, plan.Trip.Name, plan.Trip.Direction,
				plan.Vehicle, plan.Trip.StartTime, plan.Trip.EndTime, "Scheduled")));
			foreach (var trip in upcoming)
				result.TryAdd(trip.ScheduledTripId, trip);
		}
		return new(day.Date, day.Today, day.TimeZone,
			result.Values.OrderBy(trip => trip.StartTime).ThenBy(trip => trip.RouteName).ToArray());
	}

	public virtual async Task<TransportAttendanceDetailDto> GetTripAsync(TransportAttendanceScope input, Guid tripId)
	{
		var day = await ResolveDayAsync(input);
		EnsureInYear(day);
		var run = await FindRunAsync(day, tripId);
		if (run != null)
			return await ToDetailAsync(run);
		if (!day.Access.IsOffice && day.Date != day.Today)
			throw new EntityNotFoundException(typeof(TransportAttendanceRun), tripId);
		EnsureToday(day);
		var roster = await planning.BuildRosterAsync(await GetUpcomingPlanAsync(input.AcademicYearId, day, tripId), day.Date);
		return await planning.WithMemberCodesAsync(input.AcademicYearId, roster);
	}

	[Authorize(Write)]
	[UnitOfWork(isTransactional: true)]
	public virtual async Task<TransportAttendanceDetailDto> StartAsync(TransportAttendanceScope input, Guid tripId)
	{
		await dependencyLock.AcquireAttendanceAsync(tripId);
		var day = await ResolveDayAsync(input);
		EnsureInYear(day);
		EnsureToday(day);
		var existing = await FindRunAsync(day, tripId);
		if (existing != null)
			return await ToDetailAsync(existing);

		var run = await CreateRunAsync(input.AcademicYearId, day, tripId);
		await runs.InsertAsync(run, autoSave: true);
		return await ToDetailAsync(run);
	}

	[Authorize(Write)]
	[UnitOfWork(isTransactional: true)]
	public virtual async Task<TransportAttendanceDetailDto> MarkAsync(TransportAttendanceScope input, Guid tripId, MarkTransportAttendanceDto mark)
	{
		if (mark.StopId is not { } stopId)
			throw new BusinessException(TransportErrorCodes.AttendanceInvalid).WithData("Reason", "MissingStop");
		var (run, isNew) = await GetRunForWriteAsync(input, tripId, mark.Version);
		var markedAt = DateTimeOffset.UtcNow;
		run.Mark(mark.MemberId, stopId, mark.Action, mark.Reason, CurrentUser.Id!.Value, markedAt);
		await SaveRunAsync(run, isNew);
		await LazyServiceProvider.LazyGetRequiredService<TransportWorkflowNotificationCapture>()
			.CaptureAttendanceAsync(run, mark.MemberId, mark.Action, markedAt);
		return await ToDetailAsync(run);
	}

	[Authorize(Write)]
	[UnitOfWork(isTransactional: true)]
	public virtual async Task<TransportAttendanceDetailDto> CloseAsync(TransportAttendanceScope input, Guid tripId, CloseTransportAttendanceDto close)
	{
		var (run, isNew) = await GetRunForWriteAsync(input, tripId, close.Version);
		run.Close(close.BusChecked, CurrentUser.Id!.Value, DateTimeOffset.UtcNow);
		await SaveRunAsync(run, isNew);
		return await ToDetailAsync(run);
	}

	private async Task<(TransportAttendanceRun Run, bool IsNew)> GetRunForWriteAsync(TransportAttendanceScope input, Guid tripId, string? version)
	{
		await dependencyLock.AcquireAttendanceAsync(tripId);
		var day = await ResolveDayAsync(input);
		EnsureInYear(day);
		if (!day.Access.IsOffice) EnsureToday(day);
		var run = await FindRunAsync(day, tripId);
		if (run == null)
		{
			if (version != null)
				throw new EntityNotFoundException(typeof(TransportAttendanceRun), tripId);
			EnsureToday(day);
			return (await CreateRunAsync(input.AcademicYearId, day, tripId), true);
		}
		if (run.ConcurrencyStamp != version)
			throw new AbpDbConcurrencyException();
		if (day.Date == day.Today && !run.ClosedAt.HasValue)
		{
			var trip = await trips.GetAsync(item => item.Id == tripId && item.TenantId == run.TenantId && item.AcademicYearId == run.AcademicYearId);
			await rosterAccess.CaptureCrewAsync(run, trip);
		}
		return (run, false);
	}

	private async Task<TransportAttendanceRun> CreateRunAsync(Guid yearId, Day day, Guid tripId)
	{
		var plan = await GetUpcomingPlanAsync(yearId, day, tripId);
		var detail = await planning.BuildRosterAsync(plan, day.Date);
		var run = new TransportAttendanceRun(GuidGenerator.Create(), CurrentTenant.Id!.Value, yearId,
			plan.Trip, day.Date, plan.Route.RouteName, plan.Vehicle, detail.Stops, detail.Riders,
			CurrentUser.Id!.Value, DateTimeOffset.UtcNow);
		await rosterAccess.CaptureCrewAsync(run, plan.Trip);
		return run;
	}

	private Task<TransportAttendanceRun> SaveRunAsync(TransportAttendanceRun run, bool isNew) =>
		isNew ? runs.InsertAsync(run, autoSave: true) : runs.UpdateAsync(run, autoSave: true);

	private async Task<Day> ResolveDayAsync(TransportAttendanceScope input)
	{
		if (CurrentTenant.Id is not { } tenantId || CurrentUser.Id is not { } userId)
			throw new AbpAuthorizationException();
		input.AcademicYearId = await academicScope.ResolveYearIdAsync(input.AcademicYearId, input.AcademicMediumId);
		var access = await rosterAccess.ResolveAsync(tenantId, userId, input.AcademicYearId);
		var year = await academicScope.RequireTenantYearAsync(input.AcademicYearId);

		var zone = await timeZones.GetAsync();
		var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, zone));
		var date = input.Date ?? today;
		var timeZone = TimeZoneInfo.TryConvertWindowsIdToIanaId(zone.Id, out var ianaId) ? ianaId : zone.Id;
		var dayRuns = (await runs.GetQueryableAsync()).Where(run => run.TenantId == tenantId && run.AcademicYearId == year.Id && run.ServiceDate == date);
		var assignedTrips = access.FilterTrips((await trips.GetQueryableAsync()).Where(trip => trip.TenantId == tenantId && trip.AcademicYearId == year.Id));
		var visibleRuns = dayRuns;
		if (!access.IsOffice)
		{
			var isDriver = access.Drivers.Length > 0;
			var isConductor = access.Conductors.Length > 0;
			visibleRuns = dayRuns.Where(run => date == today && run.ClosedAt == null
				? assignedTrips.Any(trip => trip.Id == run.ScheduledTripId)
				: (isDriver && run.DriverUserId == userId) || (isConductor && run.ConductorUserId == userId));
		}
		var upcoming = assignedTrips.Where(trip => !dayRuns.Any(run => run.ScheduledTripId == trip.Id));
		return new(date, today, timeZone, date >= DateOnly.FromDateTime(year.StartDate) && date <= DateOnly.FromDateTime(year.EndDate),
			access, visibleRuns, upcoming);
	}

	private Task<TransportAttendanceRun?> FindRunAsync(Day day, Guid tripId) =>
		AsyncExecuter.SingleOrDefaultAsync(day.VisibleRuns.Where(run => run.ScheduledTripId == tripId));

	private async Task<TransportAttendancePlanningReader.Plan> GetUpcomingPlanAsync(Guid yearId, Day day, Guid tripId)
	{
		var plans = await planning.GetPlansAsync(yearId, day.Date, day.UpcomingTrips);
		return await AsyncExecuter.SingleOrDefaultAsync(plans.Where(plan => plan.Trip.Id == tripId))
			?? throw new EntityNotFoundException(typeof(TransportScheduledTrip), tripId);
	}

	private static void EnsureToday(Day day)
	{
		if (day.Date != day.Today)
			throw new BusinessException(TransportErrorCodes.AttendanceInvalid).WithData("Reason", "NotToday");
	}

	private static void EnsureInYear(Day day)
	{
		if (!day.InYear)
			throw new BusinessException(TransportErrorCodes.AttendanceInvalid).WithData("Reason", "OutsideAcademicYear");
	}

	private Task<TransportAttendanceDetailDto> ToDetailAsync(TransportAttendanceRun run) =>
		planning.WithMemberCodesAsync(run.AcademicYearId, new(new(run.ScheduledTripId, run.RouteName, run.TripName,
			run.Direction, run.Vehicle, run.StartTime, run.EndTime, run.ClosedAt.HasValue ? "Completed" : "InProgress"),
			run.ConcurrencyStamp, run.GetStops(), run.GetRiders()));

	private sealed record Day(DateOnly Date, DateOnly Today, string TimeZone, bool InYear, AttendanceAccess Access,
		IQueryable<TransportAttendanceRun> VisibleRuns, IQueryable<TransportScheduledTrip> UpcomingTrips);
}
