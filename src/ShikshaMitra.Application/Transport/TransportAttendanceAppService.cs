using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Seeders;
using ShikshaMitra.Transport.Notifications;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.TenantSettings.EducationMediums;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.Data;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Transport;

[Authorize(ShikshaMitraSubmodulePermissions.Transport.Attendance.View)]
[RemoteService(false)]
public class TransportAttendanceAppService(
	IRepository<TransportAttendanceRun, Guid> runs,
	IRepository<AcademicYear, Guid> years,
	IRepository<EducationMedium, Guid> media,
	IUserScopeService userScopes,
	IUserScopeResolutionRepository scopeAssignments,
	NotificationSchoolTimeZone timeZones,
	TransportAttendancePlanningReader planning) : ApplicationService, ITransportAttendanceAppService
{
	private const string Write = ShikshaMitraSubmodulePermissions.Transport.Attendance.Add;

	public virtual async Task<TransportAttendanceDayDto> GetDayAsync(TransportAttendanceScope input)
	{
		var day = await ResolveDayAsync(input);
		if (!day.InYear)
			return new(day.Date, day.Today, day.TimeZone, []);

		var query = await DayRunsAsync(input, day.Date);
		var savedTrips = await AsyncExecuter.ToListAsync(query.Select(run => new TransportAttendanceTripDto(
			run.ScheduledTripId, run.RouteName, run.TripName, run.Direction, run.Vehicle, run.StartTime, run.EndTime,
			run.ClosedAt.HasValue ? "Completed" : "InProgress")));
		var result = savedTrips.ToDictionary(trip => trip.ScheduledTripId);
		if (day.Date == day.Today)
		{
			var plans = await planning.GetPlansAsync(input.AcademicMediumId, day.Date);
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
		var run = await FindRunAsync(input, day.Date, tripId);
		if (run != null)
			return ToDetail(run);
		EnsureToday(day);
		return await planning.BuildRosterAsync(await planning.GetPlanAsync(input.AcademicMediumId, day.Date, tripId), day.Date);
	}

	[Authorize(Write)]
	public virtual async Task<TransportAttendanceDetailDto> StartAsync(TransportAttendanceScope input, Guid tripId)
	{
		var day = await ResolveDayAsync(input);
		EnsureInYear(day);
		EnsureToday(day);
		var existing = await FindRunAsync(input, day.Date, tripId);
		if (existing != null)
			return ToDetail(existing);

		var plan = await planning.GetPlanAsync(input.AcademicMediumId, day.Date, tripId);
		var detail = await planning.BuildRosterAsync(plan, day.Date);
		var run = new TransportAttendanceRun(GuidGenerator.Create(), CurrentTenant.Id!.Value, input.AcademicYearId,
			plan.Trip, day.Date, plan.Route.RouteName, plan.Vehicle, detail.Stops, detail.Riders,
			CurrentUser.Id!.Value, DateTimeOffset.UtcNow);
		await runs.InsertAsync(run, autoSave: true);
		return ToDetail(run);
	}

	[Authorize(Write)]
	public virtual async Task<TransportAttendanceDetailDto> MarkAsync(TransportAttendanceScope input, Guid tripId, MarkTransportAttendanceDto mark)
	{
		if (mark.StopId is not { } stopId)
			throw new BusinessException(TransportErrorCodes.AttendanceInvalid).WithData("Reason", "MissingStop");
		var run = await GetRunForWriteAsync(input, tripId, mark.Version);
		var markedAt = DateTimeOffset.UtcNow;
		run.Mark(mark.MemberId, stopId, mark.Action, mark.Reason, CurrentUser.Id!.Value, markedAt);
		await runs.UpdateAsync(run, autoSave: true);
		await LazyServiceProvider.LazyGetRequiredService<TransportWorkflowNotificationCapture>()
			.CaptureAttendanceAsync(run, mark.MemberId, mark.Action, markedAt);
		return ToDetail(run);
	}

	[Authorize(Write)]
	public virtual async Task<TransportAttendanceDetailDto> CloseAsync(TransportAttendanceScope input, Guid tripId, CloseTransportAttendanceDto close)
	{
		var run = await GetRunForWriteAsync(input, tripId, close.Version);
		run.Close(close.BusChecked, CurrentUser.Id!.Value, DateTimeOffset.UtcNow);
		await runs.UpdateAsync(run, autoSave: true);
		return ToDetail(run);
	}

	private async Task<TransportAttendanceRun> GetRunForWriteAsync(TransportAttendanceScope input, Guid tripId, string version)
	{
		var day = await ResolveDayAsync(input);
		EnsureInYear(day);
		var run = await FindRunAsync(input, day.Date, tripId) ?? throw new EntityNotFoundException(typeof(TransportAttendanceRun), tripId);
		if (run.ConcurrencyStamp != version)
			throw new AbpDbConcurrencyException();
		return run;
	}

	private async Task<Day> ResolveDayAsync(TransportAttendanceScope input)
	{
		if (CurrentTenant.Id is not { } tenantId || CurrentUser.Id is not { } userId)
			throw new AbpAuthorizationException();
		var year = await years.FindAsync(input.AcademicYearId);
		var mediumQuery = await media.GetQueryableAsync();
		var selected = await AsyncExecuter.SingleOrDefaultAsync(mediumQuery
			.Where(medium => medium.Id == input.AcademicMediumId && medium.TenantId == tenantId)
			.Select(medium => new { Medium = medium, medium.EducationBoard.AcademicYearId }));
		if (year?.TenantId != tenantId || selected == null
			|| !await CanAccessRosterAsync(tenantId, userId, year.Id, selected.Medium))
			throw new AbpAuthorizationException();
		if (selected.AcademicYearId != year.Id)
			throw new BusinessException(TransportErrorCodes.AttendanceScopeMismatch);

		var zone = await timeZones.GetAsync();
		var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, zone));
		var date = input.Date ?? today;
		var timeZone = TimeZoneInfo.TryConvertWindowsIdToIanaId(zone.Id, out var ianaId) ? ianaId : zone.Id;
		return new(date, today, timeZone, date >= DateOnly.FromDateTime(year.StartDate) && date <= DateOnly.FromDateTime(year.EndDate));
	}

	private async Task<bool> CanAccessRosterAsync(Guid tenantId, Guid userId, Guid yearId, EducationMedium medium)
	{
		var scope = await userScopes.GetAssignedAcademicScopeAsync(userId);
		if (scope.TenantId != tenantId || !scope.HasAnyAccess)
			return false;
		if (scope.HasAcademicYearWideScope(yearId))
			return true;

		// Check the year, board and medium on the same assignment. Trips span classes and divisions.
		var assignments = await scopeAssignments.GetAssignmentsAsync([userId]);
		return assignments.Any(assignment => assignment.TenantId == tenantId && assignment.IsActive
			&& !AcademicPermissionUserScopeSyncer.IsDerivedScope(assignment)
			&& (assignment.AcademicYearId == null || assignment.AcademicYearId == yearId)
			&& assignment.EducationBoardId == medium.EducationBoardId
			&& (assignment.GrantsAllMediumsInBoard()
				|| assignment.EducationMediumId == medium.Id && assignment.GrantsAllMediumStagesInMedium()));
	}

	private async Task<IQueryable<TransportAttendanceRun>> DayRunsAsync(TransportAttendanceScope input, DateOnly date)
	{
		var tenantId = CurrentTenant.Id;
		var query = await runs.GetQueryableAsync();
		return query.Where(run => run.TenantId == tenantId && run.AcademicYearId == input.AcademicYearId
			&& run.AcademicMediumId == input.AcademicMediumId && run.ServiceDate == date);
	}

	private async Task<TransportAttendanceRun?> FindRunAsync(TransportAttendanceScope input, DateOnly date, Guid tripId) =>
		await AsyncExecuter.SingleOrDefaultAsync((await DayRunsAsync(input, date)).Where(run => run.ScheduledTripId == tripId));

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

	private static TransportAttendanceDetailDto ToDetail(TransportAttendanceRun run) =>
		new(new(run.ScheduledTripId, run.RouteName, run.TripName, run.Direction, run.Vehicle, run.StartTime, run.EndTime,
			run.ClosedAt.HasValue ? "Completed" : "InProgress"), run.ConcurrencyStamp, run.GetStops(), run.GetRiders());

	private sealed record Day(DateOnly Date, DateOnly Today, string TimeZone, bool InYear);
}
