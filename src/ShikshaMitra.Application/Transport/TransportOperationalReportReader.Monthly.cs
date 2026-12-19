using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;

namespace ShikshaMitra.Transport;

public partial class TransportOperationalReportReader
{
	private async Task<TransportReportPreviewDto> ReadMonthlyAsync(TransportReportRequestDto input, ReportPeriod period)
	{
		var tenantId = CurrentTenant.Id;
		var data = await LoadRoutesAsync(input);
		var population = await LoadPopulationAsync(input, period.From, period.To, studentsOnly: true);
		var students = population.Students.Keys.ToArray();
		var from = SchoolDateStartUtc(period.From, period);
		var to = SchoolDateStartUtc(period.To.AddDays(1), period);
		var requests = await LoadAsync<TransportApplication>(request => request.TenantId == tenantId && request.AcademicYearId == input.AcademicYearId &&
			request.StudentId.HasValue && Enumerable.Contains(students, request.StudentId.Value) && request.CreationTime >= from && request.CreationTime < to);
		var runs = await LoadRunsAsync(input, period);
		var memberStudentIds = population.Members.ToDictionary(member => member.Id, member => member.StudentId!.Value);
		var runRiders = runs.ToDictionary(run => run.Id, run => run.GetRiders().Where(rider => memberStudentIds.ContainsKey(rider.MemberId)).ToArray());
		var currentTrips = data.Trips.Where(trip => IsPublished(trip, data)).ToArray();
		var compliance = await LoadAsync<TransportVehicleCompliance>(row => row.TenantId == tenantId && row.AcademicYearId == input.AcademicYearId);
		var expiredVehicles = compliance.Where(row => data.Vehicles.ContainsKey(row.VehicleId) && VehicleCompliance(row)
			.Any(document => document.Expiry.HasValue && DateOnly.FromDateTime(document.Expiry.Value) < period.Today)).Select(row => row.VehicleId).Distinct().Count();
		var rows = new List<object?[]>();
		var reportedStudentIds = new HashSet<Guid>();
		for (var month = new DateOnly(period.From.Year, period.From.Month, 1); month <= period.To && month <= period.Today; month = month.AddMonths(1))
		{
			var first = month < period.From ? period.From : month;
			var last = month.AddMonths(1).AddDays(-1);
			if (last > period.To) last = period.To;
			if (last > period.Today) last = period.Today;
			var allocation = population.At(last, data.Routes);
			var monthlyRuns = runs.Where(run => run.ServiceDate >= first && run.ServiceDate <= last).ToArray();
			var monthlyRequests = requests.Where(request => LocalDate(request.CreationTime, period) >= first && LocalDate(request.CreationTime, period) <= last).ToArray();
			var riders = monthlyRuns.SelectMany(run => runRiders[run.Id]).ToArray();
			var isCurrentSnapshot = last == period.Today;
			var capacity = isCurrentSnapshot && currentTrips.Length > 0 && currentTrips.All(trip => Capacity(trip, data).HasValue)
				? currentTrips.Sum(trip => Capacity(trip, data)!.Value) : (int?)null;
			rows.Add([first.ToString("MMM yyyy", CultureInfo.InvariantCulture), first, last, allocation.Select(row => row.Member.StudentId).Distinct().Count(),
				monthlyRuns.Select(run => run.RouteName).Distinct().Count(), monthlyRuns.Length, monthlyRuns.Count(run => run.ClosedAt.HasValue),
				riders.Length, riders.Count(rider => rider.BoardedAt.HasValue), riders.Count(rider => rider.DroppedAt.HasValue),
				riders.Count(rider => rider.DidNotRideReason != null), riders.Count(rider => ExceptionsFor(rider).Any()),
				monthlyRequests.Length, monthlyRequests.Count(request => request.Status == TransportApplicationStatus.Approved),
				monthlyRequests.Count(request => request.Status is TransportApplicationStatus.Pending or TransportApplicationStatus.Hold),
				isCurrentSnapshot ? currentTrips.Select(trip => trip.RouteId).Distinct().Count() : null, capacity,
				isCurrentSnapshot ? expiredVehicles : null]);
			reportedStudentIds.UnionWith(allocation.Select(row => row.Member.StudentId).OfType<Guid>());
			reportedStudentIds.UnionWith(riders.Select(rider => memberStudentIds[rider.MemberId]));
			reportedStudentIds.UnionWith(monthlyRequests.Select(request => request.StudentId).OfType<Guid>());
		}
		return Report(["Month", "Period from", "Period to", "Assigned students (period end)", "Routes with recorded runs", "Runs started", "Runs completed",
			"Recorded roster visits", "Boardings", "Drop-offs", "Non-riders", "Rider exceptions", "Requests received", "Approved (current status)",
			"Pending / hold (current status)", "Published routes (current)", "Directional seat capacity (current)", "Vehicles with expired documents (current)"], rows, reportedStudentIds);
	}
}
