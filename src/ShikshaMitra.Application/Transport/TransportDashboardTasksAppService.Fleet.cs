using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Common;

namespace ShikshaMitra.Transport;

public partial class TransportDashboardTasksAppService
{
	private async Task<TransportVehicle[]> ReadFleetAsync(ReadScope scope)
	{
		if (scope.Fleet != null) return scope.Fleet;
		var query = (await vehicles.GetQueryableAsync()).Where(vehicle => vehicle.TenantId == scope.TenantId &&
			vehicle.AcademicYearId == scope.YearId && (vehicle.Status == TransportVehicleStatus.Active || vehicle.Status == TransportVehicleStatus.Maintenance));
		if (scope.RouteId.HasValue || scope.Direction != "Both")
		{
			var vehicleIds = (await GetPublishedTimingsAsync(scope)).Select(trip => trip.VehicleId).OfType<Guid>().Distinct().ToArray();
			query = query.Where(vehicle => Enumerable.Contains(vehicleIds, vehicle.Id));
		}
		scope.Fleet = (await AsyncExecuter.ToListAsync(query)).ToArray();
		return scope.Fleet;
	}

	private async Task<TransportDashboardTaskRowDto[]> ReadExpiredDocumentsAsync(ReadScope scope)
	{
		var fleet = (await ReadFleetAsync(scope)).ToDictionary(vehicle => vehicle.Id);
		var ids = fleet.Keys.ToArray();
		if (ids.Length == 0) return [];
		var complianceRows = await compliance.GetListAsync(row => row.TenantId == scope.TenantId && row.AcademicYearId == scope.YearId &&
			Enumerable.Contains(ids, row.VehicleId));
		var result = new List<TransportDashboardTaskRowDto>();
		foreach (var row in complianceRows)
		{
			Add(row, "Insurance", row.InsuranceExpiryDate);
			Add(row, "PUC", row.PucExpiryDate);
			Add(row, "Fitness", row.FitnessExpiryDate);
		}
		return result.ToArray();

		void Add(TransportVehicleCompliance row, string name, DateTime? expiresAt)
		{
			if (expiresAt is not DateTime value || DateOnly.FromDateTime(value) >= scope.Today) return;
			result.Add(new($"{row.Id}:{name}", fleet[row.VehicleId].RegistrationNo, null, $"{name} expired", null, null,
				null, DateOnly.FromDateTime(value), "Expired", new("vehicle", row.VehicleId, Section: "compliance")));
		}
	}

	private async Task<TransportDashboardTaskRowDto[]> ReadExpiredLicencesAsync(ReadScope scope)
	{
		var today = scope.Today.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
		var profiles = (await staff.GetQueryableAsync()).Where(profile => profile.TenantId == scope.TenantId &&
			profile.AcademicYearId == scope.YearId && profile.Status == TransportStaffStatus.Active &&
			profile.Role == TransportStaffRole.Driver && profile.LicenseExpiryDate.HasValue && profile.LicenseExpiryDate < today);
		if (scope.RouteId.HasValue || scope.Direction != "Both")
		{
			var driverIds = (await GetPublishedTimingsAsync(scope)).Select(trip => trip.DriverStaffId).OfType<Guid>().Distinct().ToArray();
			profiles = profiles.Where(profile => Enumerable.Contains(driverIds, profile.Id));
		}
		var scopedEmployees = await staffAccess.GetScopedEmployeesAsync();
		var rows = await AsyncExecuter.ToListAsync(from profile in profiles
			join employee in scopedEmployees on profile.EmployeeId equals employee.Id
			where employee.EmployeeStatusType == null || employee.EmployeeStatusType == EmployeeStatusType.Active
			select new { profile.Id, profile.LicenseExpiryDate, employee.FirstName, employee.MiddleName, employee.LastName, employee.EmployeeCode });
		return rows.Select(row => new TransportDashboardTaskRowDto(row.Id.ToString(), EmployeeDisplayName(row.FirstName, row.MiddleName,
			row.LastName, row.EmployeeCode), null, "Driving licence expired", null, null, null,
			DateOnly.FromDateTime(row.LicenseExpiryDate!.Value), "Expired", new("staff", row.Id))).ToArray();
	}

	private async Task<TransportDashboardTaskRowDto[]> ReadMissingDocumentsAsync(ReadScope scope)
	{
		var fleet = await ReadFleetAsync(scope);
		var required = await requiredDocuments.GetListAsync(doc => doc.TenantId == scope.TenantId && doc.AcademicYearId == scope.YearId &&
			doc.IsRequired && doc.IsActive);
		if (fleet.Length == 0 || required.Count == 0) return [];
		var vehicleIds = fleet.Select(vehicle => vehicle.Id).ToArray();
		var documentIds = required.Select(document => document.Id).ToArray();
		var uploaded = (await AsyncExecuter.ToListAsync((await documents.GetQueryableAsync()).Where(document =>
			document.TenantId == scope.TenantId && document.AcademicYearId == scope.YearId &&
			Enumerable.Contains(vehicleIds, document.VehicleId) && Enumerable.Contains(documentIds, document.RequiredDocumentId))
			.Select(document => new { document.VehicleId, document.RequiredDocumentId })))
			.Select(document => (document.VehicleId, document.RequiredDocumentId)).ToHashSet();
		return fleet.SelectMany(vehicle => required.Where(document => !uploaded.Contains((vehicle.Id, document.Id)))
			.Select(document => new TransportDashboardTaskRowDto($"{vehicle.Id}:{document.Id}", vehicle.RegistrationNo, null,
				document.Name, null, null, null, null, "Missing", new("vehicle", vehicle.Id, Section: "documents")))).ToArray();
	}

	private async Task<TransportDashboardTaskRowDto[]> ReadServiceDueAsync(ReadScope scope)
	{
		if (scope.MaintenanceRows != null) return scope.MaintenanceRows;
		var fleet = (await ReadFleetAsync(scope)).ToDictionary(vehicle => vehicle.Id);
		var ids = fleet.Keys.ToArray();
		if (ids.Length == 0) return [];
		var records = await maintenance.GetListAsync(record => record.TenantId == scope.TenantId && record.AcademicYearId == scope.YearId &&
			Enumerable.Contains(ids, record.VehicleId));
		var threshold = scope.Today.AddDays(30);
		scope.MaintenanceRows = records.OrderByDescending(record => record.ServiceDate).ThenByDescending(record => record.CreationTime)
			.ThenBy(record => record.Id).DistinctBy(record => (record.VehicleId, record.ServiceType))
			.Where(record => record.NextServiceDate.HasValue && DateOnly.FromDateTime(record.NextServiceDate.Value) <= threshold)
			.Select(record => new TransportDashboardTaskRowDto(record.Id.ToString(), fleet[record.VehicleId].RegistrationNo, null,
				record.ServiceType, null, null, DateOnly.FromDateTime(record.ServiceDate), DateOnly.FromDateTime(record.NextServiceDate!.Value),
				DateOnly.FromDateTime(record.NextServiceDate.Value) < scope.Today ? "Overdue" :
				DateOnly.FromDateTime(record.NextServiceDate.Value) == scope.Today ? "Due today" : "Due soon", new("vehicle", record.VehicleId, Section: "maintenance")))
			.ToArray();
		return scope.MaintenanceRows;
	}

	private async Task<TransportDashboardTaskRowDto[]> ReadFarePendingAsync(ReadScope scope)
	{
		var activeRoutes = (await GetSnapshotRoutesAsync(scope)).Routes.Where(route => route.Status == TransportRecordStatus.Active &&
			!route.IsPlanningDraft).ToArray();
		var routeIds = activeRoutes.Select(route => route.Id).ToArray();
		if (routeIds.Length == 0) return [];
		var model = await pricing.ResolveAsync(scope.YearId, scope.ServiceDate);
		if (model == null || (model.Model == nameof(TransportPricingModelType.SchoolFixed) && !model.Amount.HasValue) ||
			(model.Model == nameof(TransportPricingModelType.DistanceBased) && model.RatePerKm is not > 0))
			return activeRoutes.Select(route => Row(route, "Pricing model incomplete", true)).ToArray();
		if (model.Model == nameof(TransportPricingModelType.SchoolFixed)) return [];
		var activeStopIds = (await AsyncExecuter.ToListAsync((await stops.GetQueryableAsync()).Where(stop => stop.TenantId == scope.TenantId &&
			stop.AcademicYearId == scope.YearId && stop.Status == TransportRecordStatus.Active).Select(stop => stop.Id))).ToArray();
		var links = await routeStops.GetListAsync(link => link.TenantId == scope.TenantId && Enumerable.Contains(routeIds, link.RouteId) &&
			Enumerable.Contains(activeStopIds, link.StopId));
		HashSet<Guid> missingRoutes;
		if (model.Model == nameof(TransportPricingModelType.DistanceBased))
		{
			var distances = await stopPricing.GetDistancesForRoutesAsync(scope.YearId, routeIds, activeStopIds);
			missingRoutes = links.Where(link => !distances.ContainsKey((link.RouteId, link.StopId))).Select(link => link.RouteId).ToHashSet();
		}
		else
		{
			var prices = await stopPricing.GetPricesForRoutesAsync(scope.YearId, routeIds, activeStopIds, scope.ServiceDate);
			missingRoutes = links.Where(link => !prices.TryGetValue((link.RouteId, link.StopId), out var price) || price.Amount == null)
				.Select(link => link.RouteId).ToHashSet();
		}
		return activeRoutes.Where(route => missingRoutes.Contains(route.Id)).Select(route => Row(route,
			model.Model == nameof(TransportPricingModelType.DistanceBased) ? "Stop distance missing" : "Stop pricing missing", false)).ToArray();

		TransportDashboardTaskRowDto Row(TransportRoute route, string reason, bool schoolModel) => new(route.Id.ToString(), route.RouteName, null,
			reason, route.RouteName, null, scope.ServiceDate, null, "Pending", schoolModel
				? new("pricing", route.Id, route.Id) : new("route", route.Id, route.Id, Section: "pricing"));
	}

	private static string EmployeeDisplayName(string? first, string? middle, string? last, string fallback)
	{
		var name = string.Join(' ', new[] { first, middle, last }.Where(value => !string.IsNullOrWhiteSpace(value)));
		return string.IsNullOrWhiteSpace(name) ? fallback : name;
	}
}
