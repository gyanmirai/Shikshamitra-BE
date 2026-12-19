using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Students;
using ShikshaMitra.Students.Records;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.Transport;

public partial class TransportOperationalReportReader
{
	private async Task<TransportReportPreviewDto> ReadStudentsAsync(TransportReportRequestDto input, ReportPeriod period)
	{
		var data = await LoadRoutesAsync(input, withFleet: false);
		if (input.ReportType == "RequestRegister") return await RequestRegisterAsync(input, period, data);
		var population = await LoadPopulationAsync(input, period.AsOf, period.AsOf, studentsOnly: true);
		var allocations = population.At(period.AsOf, data.Routes).Where(rider => MatchesAllocation(input, rider)).ToArray();
		if (input.ReportType == "ClassTransportSummary")
		{
			var (eligible, unverified) = await GetClassStrengthAsync(input, period, population);
			var enrolled = eligible.GroupBy(student => new { student.StandardId, student.Standard, student.DivisionId, student.Division });
			var allocated = allocations.Select(row => row.Member.StudentId).OfType<Guid>().ToHashSet();
			var groups = enrolled.OrderBy(group => group.Key.Standard).ThenBy(group => group.Key.Division).Select(group =>
			{
				var users = group.Count(student => allocated.Contains(student.Id));
				return new { group.Key, Total = group.Count(), Users = users };
			}).ToArray();
			var populationLabel = period.AsOf < period.Today ? "Verified enrolled students" : "Enrolled students (current)";
			return Report(["Class", "Division", populationLabel, "Transport users", "Other enrolled students", "Transport adoption (%)"],
				groups.Select(group => new object?[] { group.Key.Standard, group.Key.Division, group.Total, group.Users,
					group.Total - group.Users, Math.Round((decimal)group.Users * 100 / group.Total, 2) }),
				eligible.Select(student => student.Id), new() { ["Enrolled students"] = groups.Sum(group => group.Total),
					["Transport users"] = groups.Sum(group => group.Users), ["Historical placements unverified"] = unverified });
		}
		var identityIds = allocations.Select(row => row.Member.StudentId).OfType<Guid>().Distinct().ToArray();
		var studentIdentity = await identities.GetAsync(input.AcademicYearId, identityIds);
		return Report(["Student", "GR / application no.", "Class", "Division", "Route code", "Route", "Service", "Pickup stop", "Drop stop", "Effective from", "Effective to"],
			allocations.OrderBy(row => row.Member.DisplayName).Select(row =>
			{
				var student = row.Member.StudentId.HasValue ? population.Students.GetValueOrDefault(row.Member.StudentId.Value) : null;
				var identity = row.Member.StudentId.HasValue ? studentIdentity.GetValueOrDefault(row.Member.StudentId.Value) : null;
				var route = data.Routes.GetValueOrDefault(row.Assignment.RouteId);
				return new object?[] { student?.Name?.Trim() ?? row.Member.DisplayName, identity?.GrNumber ?? identity?.ApplicationNumber ?? student?.GrNumber ?? row.Member.MemberCode,
					identity?.StandardName ?? student?.Standard ?? row.Member.ClassName, student?.Division ?? row.Member.DivisionName,
					route?.RouteCode, route?.RouteName, row.Direction, StopName(data, row.PickupStop), StopName(data, row.DropStop),
					row.Assignment.EffectiveFrom, row.Assignment.EffectiveTo };
			}), identityIds, new() { ["Assigned students"] = identityIds.Length });
	}

	private async Task<(StudentInfo[] Eligible, int Unverified)> GetClassStrengthAsync(TransportReportRequestDto input,
		ReportPeriod period, AllocationPopulation population)
	{
		if (period.AsOf >= period.Today) return (population.Students.Values.Where(student => student.Status == StudentLifeCycleStatusEnum.Enrolled).ToArray(), 0);
		var ids = population.Students.Keys.ToArray();
		var enrollmentScope = LazyServiceProvider.LazyGetRequiredService<StudentRecordsEnrollmentScopeService>();
		var source = await enrollmentScope.GetDirectoryProjectionAsync();
		var enrollments = await AsyncExecuter.ToListAsync(source.Where(placement => placement.Enrollment.AcademicYearId == input.AcademicYearId &&
			Enumerable.Contains(ids, placement.Enrollment.StudentId)).Select(placement => placement.Enrollment));
		var dated = enrollments.ToLookup(enrollment => enrollment.StudentId);
		var eligible = new List<StudentInfo>();
		var unverified = 0;
		foreach (var student in population.Students.Values)
		{
			var placement = dated[student.Id].Select(enrollment => enrollment.AttendancePlacementOn(Timestamp(period.AsOf)))
				.Where(placement => placement != null).OrderByDescending(placement => placement!.Date).FirstOrDefault();
			if (placement == null || placement.IsActive && (placement.StandardId != student.StandardId || placement.DivisionId != student.DivisionId))
				unverified++;
			else if (placement.IsActive) eligible.Add(student);
		}
		return (eligible.ToArray(), unverified);
	}

	private async Task<TransportReportPreviewDto> RequestRegisterAsync(TransportReportRequestDto input, ReportPeriod period, RouteData data)
	{
		var tenantId = CurrentTenant.Id;
		var students = (await LoadStudentsAsync(input)).ToDictionary(student => student.Id);
		var studentIds = students.Keys.ToArray();
		var start = SchoolDateStartUtc(period.From, period);
		var end = SchoolDateStartUtc(period.To.AddDays(1), period);
		var requests = await LoadAsync<TransportApplication>(request => request.TenantId == tenantId && request.AcademicYearId == input.AcademicYearId &&
			request.StudentId.HasValue && Enumerable.Contains(studentIds, request.StudentId.Value) && request.CreationTime >= start && request.CreationTime < end);
		var rows = requests.Where(request => Matches(input.Status, request.Status.ToString()) && ServesDirection(RequestDirection(request), input.Direction) &&
			(!input.RouteId.HasValue || input.RouteId == (request.AssignedRouteId ?? request.PreferredRouteId)) &&
			(!input.StopId.HasValue || RequestStops(request).Contains(input.StopId.Value))).OrderByDescending(request => request.CreationTime).ToArray();
		var ids = rows.Select(request => request.StudentId!.Value).Distinct().ToArray();
		var identity = await identities.GetAsync(input.AcademicYearId, ids);
		return Report(["Student", "GR / application no.", "Class", "Division", "Request type", "Submitted", "Service", "Route", "Pickup stop", "Drop stop",
			"Effective start", "Status", "Reviewed", "Waiting days", "Remarks"], rows.Select(request =>
		{
			var student = students[request.StudentId!.Value];
			var details = identity.GetValueOrDefault(student.Id);
			var direction = RequestDirection(request);
			var (pickup, drop) = RequestStopPair(request);
			var routeId = request.AssignedRouteId ?? request.PreferredRouteId;
			var submitted = LocalDate(request.CreationTime, period);
			var waitingDays = request.Status is TransportApplicationStatus.Pending or TransportApplicationStatus.Hold
				? Math.Max(0, period.Today.DayNumber - submitted.DayNumber) : (int?)null;
			return new object?[] { student.Name?.Trim() ?? request.ApplicantName, details?.GrNumber ?? details?.ApplicationNumber ?? request.ApplicantCode,
				details?.StandardName ?? student.Standard ?? request.ApplicantClassName, student.Division ?? request.ApplicantDivisionName,
				request.ApplicationType, submitted, direction, routeId.HasValue ? data.Routes.GetValueOrDefault(routeId.Value)?.RouteName : null,
				StopName(data, pickup), StopName(data, drop), request.EffectiveStartDate,
				request.Status, request.ReviewedAt.HasValue ? LocalDate(request.ReviewedAt.Value, period) : null, waitingDays, request.StatusRemarks };
		}), ids, new() { ["Requests"] = rows.Length, ["Pending"] = rows.Count(request => request.Status == TransportApplicationStatus.Pending),
			["On hold"] = rows.Count(request => request.Status == TransportApplicationStatus.Hold), ["Approved"] = rows.Count(request => request.Status == TransportApplicationStatus.Approved) });
	}

	private static string? RequestDirection(TransportApplication request) => request.PickupType?.Trim().ToLowerInvariant() switch
	{
		"pickup" or "pickup only" => "Pickup",
		"drop" or "drop only" => "Drop",
		"both" or "pickup & drop" or "pickup and drop" => "Both",
		_ => request.RequestedPickupStopId.HasValue && request.RequestedDropStopId.HasValue ? "Both" :
			request.RequestedPickupStopId.HasValue ? "Pickup" : request.RequestedDropStopId.HasValue ? "Drop" : null
	};

	private static (Guid? Pickup, Guid? Drop) RequestStopPair(TransportApplication request)
	{
		var pickup = request.AssignedPickupStopId ?? request.RequestedPickupStopId;
		var drop = request.AssignedDropStopId ?? request.RequestedDropStopId;
		if (pickup.HasValue || drop.HasValue) return (pickup, drop);
		var legacy = request.AssignedStopId ?? request.RequestedStopId;
		var direction = RequestDirection(request);
		return (direction is "Pickup" or "Both" ? legacy : null, direction is "Drop" or "Both" ? legacy : null);
	}

	private static Guid[] RequestStops(TransportApplication request)
	{
		var (pickup, drop) = RequestStopPair(request);
		return new[] { pickup, drop, request.AssignedStopId ?? request.RequestedStopId }.OfType<Guid>().Distinct().ToArray();
	}

	private static DateOnly LocalDate(DateTime date, ReportPeriod period) => DateOnly.FromDateTime(
		TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(date, DateTimeKind.Utc), period.TimeZone));
}
