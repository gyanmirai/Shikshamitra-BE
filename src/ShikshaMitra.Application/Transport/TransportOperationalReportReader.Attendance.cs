using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace ShikshaMitra.Transport;

public partial class TransportOperationalReportReader
{
	private async Task<TransportReportPreviewDto> ReadAttendanceAsync(TransportReportRequestDto input, ReportPeriod period)
	{
		var data = await LoadRoutesAsync(input, withFleet: input.ReportType == "DailyRouteOperations");
		var population = await LoadPopulationAsync(input, period.From, period.To, studentsOnly: true, allAssignments: false);
		var memberIds = population.Members.ToDictionary(member => member.Id, member => member.StudentId!.Value);
		var runs = await LoadRunsAsync(input, period);
		var tripById = data.Trips.ToDictionary(trip => trip.Id);
		var selected = runs.Where(run => Matches(input.Direction, run.Direction) &&
			(!input.RouteId.HasValue || tripById.GetValueOrDefault(run.ScheduledTripId)?.RouteId == input.RouteId)).ToArray();
		if (input.ReportType == "DailyRouteOperations") return DailyOperations(input, period, data, selected, memberIds);
		var exceptions = input.ReportType == "AttendanceExceptions";
		var rows = selected.SelectMany(run => run.GetRiders().Where(rider => memberIds.ContainsKey(rider.MemberId) &&
			(!input.StopId.HasValue || rider.BoardingStopId == input.StopId || rider.DropStopId == input.StopId))
			.SelectMany(rider => exceptions ? ExceptionsFor(rider).Select(status => (Run: run, Rider: rider, Status: status)) :
				new[] { (Run: run, Rider: rider, Status: AttendanceStatus(rider)) }))
			.Where(row => Matches(input.Status, row.Status)).OrderByDescending(row => row.Run.ServiceDate).ThenBy(row => row.Run.RouteName)
			.ThenBy(row => row.Rider.Name).ToArray();
		var stopsByRun = selected.ToDictionary(run => run.Id, run => run.GetStops().GroupBy(stop => stop.Id).ToDictionary(group => group.Key, group => group.First().Name));
		return Report(["Service date", "Route", "Schedule", "Direction", "Vehicle", "Student", "Class", "Division", "Boarding stop", "Drop-off stop",
			"Boarded at", "Dropped off at", "Status", "Non-rider reason", "Flag reason"], rows.Select(row => new object?[]
		{
			row.Run.ServiceDate, row.Run.RouteName, row.Run.TripName, row.Run.Direction, row.Run.Vehicle, row.Rider.Name, row.Rider.ClassName,
			row.Rider.DivisionName, stopsByRun[row.Run.Id].GetValueOrDefault(row.Rider.BoardingStopId), stopsByRun[row.Run.Id].GetValueOrDefault(row.Rider.DropStopId),
			LocalMark(row.Rider.BoardedAt, period), LocalMark(row.Rider.DroppedAt, period), row.Status, row.Rider.DidNotRideReason, row.Rider.FlagReason
		}), rows.Select(row => memberIds[row.Rider.MemberId]), new() { [exceptions ? "Exception rows" : "Attendance rows"] = rows.Length,
			["Students"] = rows.Select(row => memberIds[row.Rider.MemberId]).Distinct().Count() });
	}

	private Task<List<TransportAttendanceRun>> LoadRunsAsync(TransportReportRequestDto input, ReportPeriod period)
	{
		var tenantId = CurrentTenant.Id;
		return LoadAsync<TransportAttendanceRun>(run => run.TenantId == tenantId &&
			run.AcademicYearId == input.AcademicYearId && run.ServiceDate >= period.From && run.ServiceDate <= period.To);
	}

	internal static string AttendanceStatus(TransportAttendanceRider rider) => rider.DroppedAt.HasValue ? "Dropped off" :
		rider.BoardedAt.HasValue ? "Boarded" : rider.DidNotRideReason != null ? "Did not ride" : "Unmarked";

	internal static IEnumerable<string> ExceptionsFor(TransportAttendanceRider rider)
	{
		if (rider.FlagReason != null) yield return "Flagged";
		if (!rider.BoardedAt.HasValue && rider.DidNotRideReason == null) yield return "Unmarked";
		if (rider.BoardedAt.HasValue && !rider.DroppedAt.HasValue) yield return "Incomplete drop-off";
	}

	private static DateTimeOffset? LocalMark(DateTimeOffset? value, ReportPeriod period) => value.HasValue
		? TimeZoneInfo.ConvertTime(value.Value, period.TimeZone) : null;

	private static TransportReportPreviewDto DailyOperations(TransportReportRequestDto input, ReportPeriod period, RouteData data,
		TransportAttendanceRun[] selected, IReadOnlyDictionary<Guid, Guid> studentByMember)
	{
		var rows = new List<(DateOnly Date, string Route, string Status, object?[] Row, Guid[] StudentIds)>();
		foreach (var run in selected)
		{
			var status = run.ClosedAt.HasValue ? "Completed" : "InProgress";
			if (!Matches(input.Status, status)) continue;
			var riders = run.GetRiders().Where(rider => studentByMember.ContainsKey(rider.MemberId)).ToArray();
			rows.Add((run.ServiceDate, run.RouteName, status, [run.ServiceDate, run.RouteName, run.TripName, run.Direction, run.Vehicle,
				run.StartTime, run.EndTime, status, LocalMark(new DateTimeOffset(DateTime.SpecifyKind(run.CreationTime, DateTimeKind.Utc)), period), LocalMark(run.ClosedAt, period),
				riders.Length, riders.Count(rider => rider.BoardedAt.HasValue), riders.Count(rider => rider.DroppedAt.HasValue),
				riders.Count(rider => rider.DidNotRideReason != null), riders.Count(rider => ExceptionsFor(rider).Any())],
				riders.Select(rider => studentByMember[rider.MemberId]).ToArray()));
		}
		// Past runs are stored evidence. Current plans can describe today's and future schedules only.
		if (Matches(input.Status, "Scheduled"))
		{
			var planned = data.Trips.Where(trip => IsPublished(trip, data) && MatchesTrip(input, trip)).ToArray();
			var recorded = selected.Select(run => (run.ScheduledTripId, run.ServiceDate)).ToHashSet();
			for (var date = period.From > period.Today ? period.From : period.Today; date <= period.To; date = date.AddDays(1))
			{
				foreach (var trip in planned.Where(trip => trip.OperatingDays.Contains((int)date.DayOfWeek) && !recorded.Contains((trip.Id, date))))
				{
					var route = data.Routes[trip.RouteId];
					rows.Add((date, route.RouteName, "Scheduled", [date, route.RouteName, trip.Name, trip.Direction, VehicleName(data, trip.VehicleId),
						trip.StartTime, trip.EndTime, "Scheduled", null, null, null, null, null, null, null], []));
				}
			}
		}
		return Report(["Service date", "Route", "Schedule", "Direction", "Vehicle", "Planned start", "Planned end", "Status", "Started at", "Completed at",
			"Recorded roster", "Boarded", "Dropped off", "Did not ride", "Riders with exceptions"], rows.OrderByDescending(row => row.Date).ThenBy(row => row.Route).Select(row => row.Row),
			rows.SelectMany(row => row.StudentIds), new() { ["Completed"] = rows.Count(row => row.Status == "Completed"),
				["In progress"] = rows.Count(row => row.Status == "InProgress"), ["Scheduled"] = rows.Count(row => row.Status == "Scheduled") });
	}
}
