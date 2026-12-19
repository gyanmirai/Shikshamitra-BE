using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Security.UserScope;
using Volo.Abp.Authorization;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.Transport;

public partial class TransportOperationalReportReader
{
	private async Task<Dictionary<Guid, Employee>> LoadScopedEmployeesAsync(Guid[] ids)
	{
		if (ids.Length == 0) return [];
		if (!await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeList.View)) return [];
		var query = await LazyServiceProvider.LazyGetRequiredService<TransportStaffEnrollmentAccess>().GetScopedEmployeesAsync();
		return (await AsyncExecuter.ToListAsync(query.Where(employee => Enumerable.Contains(ids, employee.Id))))
			.ToDictionary(employee => employee.Id);
	}

	private async Task<TransportReportPreviewDto> ReadVehiclesAsync(TransportReportRequestDto input, ReportPeriod period)
	{
		var tenantId = CurrentTenant.Id;
		var yearId = input.AcademicYearId;
		var vehicles = (await LoadAsync<TransportVehicle>(vehicle => vehicle.TenantId == tenantId && vehicle.AcademicYearId == yearId &&
			(!input.VehicleId.HasValue || input.VehicleId == vehicle.Id))).ToDictionary(vehicle => vehicle.Id);
		var vehicleIds = vehicles.Keys.ToArray();
		if (input.ReportType == "VehicleDocuments") return await VehicleDocumentsAsync(input, period, vehicles);
		if (input.ReportType == "VehicleMaintenance") return await VehicleMaintenanceAsync(input, period, vehicles);
		var routes = await LoadRoutesAsync(input, withFleet: false);
		var trips = routes.Trips.Where(trip => IsPublished(trip, routes) && trip.VehicleId.HasValue && vehicles.ContainsKey(trip.VehicleId.Value))
			.ToLookup(trip => trip.VehicleId!.Value);
		var providers = (await LoadAsync<TransportProvider>(provider => provider.TenantId == tenantId && provider.AcademicYearId == yearId))
			.ToDictionary(provider => provider.Id);
		var types = (await LoadAsync<TransportVehicleType>(type => type.TenantId == tenantId && type.AcademicYearId == yearId)).ToDictionary(type => type.Id);
		var fleet = vehicles.Values.OrderBy(vehicle => vehicle.VehicleNo).Select(vehicle => new
		{
			Vehicle = vehicle,
			Routes = JoinNames(trips[vehicle.Id].Select(trip => routes.Routes.GetValueOrDefault(trip.RouteId)?.RouteName)),
			Provider = vehicle.TransportProviderId.HasValue ? providers.GetValueOrDefault(vehicle.TransportProviderId.Value)?.Name : null,
			Availability = vehicle.Status != TransportVehicleStatus.Active ? vehicle.Status.ToString() : trips[vehicle.Id].Any() ? "Assigned" : "Unassigned"
		}).ToArray();
		if (input.ReportType == "VehicleAvailability")
		{
			var selected = fleet.Where(row => Matches(input.Status, row.Availability)).ToArray();
			return Report(["Vehicle no.", "Registration no.", "Vehicle type", "Provider", "Seats", "Assigned routes", "Published schedules", "Availability"],
				selected.Select(row => new object?[] { row.Vehicle.VehicleNo, row.Vehicle.RegistrationNo, types.GetValueOrDefault(row.Vehicle.VehicleTypeId)?.Name,
					row.Provider, row.Vehicle.SeatingCapacity, row.Routes, trips[row.Vehicle.Id].Count(), row.Availability }), summary:
				new() { ["Vehicles"] = selected.Length, ["Unassigned"] = selected.Count(row => row.Availability == "Unassigned") });
		}
		var fuelTypes = (await LoadAsync<TransportFuelType>(type => type.TenantId == tenantId && type.AcademicYearId == yearId)).ToDictionary(type => type.Id);
		return Report(["Vehicle no.", "Registration no.", "Vehicle name", "Vehicle type", "Company", "Model", "Year of manufacture", "Ownership", "Provider",
			"Fuel type", "Seats", "Assigned routes", "Status"], fleet.Where(row => Matches(input.Status, row.Vehicle.Status.ToString())).Select(row => new object?[]
		{
			row.Vehicle.VehicleNo, row.Vehicle.RegistrationNo, row.Vehicle.VehicleName, types.GetValueOrDefault(row.Vehicle.VehicleTypeId)?.Name,
			row.Vehicle.VehicleCompany, row.Vehicle.Model, row.Vehicle.YearOfManufacture, row.Vehicle.OwnershipType?.ToString() ?? row.Vehicle.Owner,
			row.Provider, fuelTypes.GetValueOrDefault(row.Vehicle.FuelTypeId)?.Name, row.Vehicle.SeatingCapacity, row.Routes, row.Vehicle.Status
		}));
	}

	private sealed record ComplianceDocument(string Name, string? Reference, DateTime? Issued, DateTime? Expiry);

	private static ComplianceDocument[] VehicleCompliance(TransportVehicleCompliance? row) =>
	[
		new("Insurance Certificate", row?.PolicyNo, row?.InsuranceIssueDate, row?.InsuranceExpiryDate),
		new("PUC Certificate", row?.PucCertificateNo, row?.PucIssueDate, row?.PucExpiryDate),
		new("Fitness Certificate", row?.FitnessCertificateNo, row?.FitnessIssueDate, row?.FitnessExpiryDate),
		new("Road Tax Receipt", row?.RoadTaxReceiptNo, row?.RoadTaxIssueDate, null)
	];

	private static string? ComplianceCategory(string name) => name.Trim().ToLowerInvariant() switch
	{
		var text when text.Contains("insurance", StringComparison.Ordinal) => "Insurance Certificate",
		var text when text.Contains("puc", StringComparison.Ordinal) || text.Contains("pollution", StringComparison.Ordinal) => "PUC Certificate",
		var text when text.Contains("fitness", StringComparison.Ordinal) => "Fitness Certificate",
		var text when text.Contains("road tax", StringComparison.Ordinal) => "Road Tax Receipt",
		_ => null
	};

	internal static string ExpiryStatus(DateTime? expiration, bool hasEvidence, DateOnly date, int horizon)
	{
		if (!expiration.HasValue) return hasEvidence ? "No expiry" : "Missing";
		var expiry = DateOnly.FromDateTime(expiration.Value);
		if (expiry < date) return "Expired";
		return expiry <= date.AddDays(horizon) ? "Expiring Soon" : "Valid";
	}

	private async Task<TransportReportPreviewDto> VehicleDocumentsAsync(TransportReportRequestDto input, ReportPeriod period, Dictionary<Guid, TransportVehicle> vehicles)
	{
		var tenantId = CurrentTenant.Id;
		var yearId = input.AcademicYearId;
		var ids = vehicles.Keys.ToArray();
		var compliance = (await LoadAsync<TransportVehicleCompliance>(row => row.TenantId == tenantId && row.AcademicYearId == yearId &&
			Enumerable.Contains(ids, row.VehicleId))).ToLookup(row => row.VehicleId);
		var definitions = await LoadAsync<TransportRequiredVehicleDocument>(row => row.TenantId == tenantId && row.AcademicYearId == yearId && row.IsActive);
		var definitionIds = definitions.Select(definition => definition.Id).ToArray();
		var uploads = (await LoadAsync<TransportVehicleDocument>(row => row.TenantId == tenantId && row.AcademicYearId == yearId &&
			Enumerable.Contains(ids, row.VehicleId) && Enumerable.Contains(definitionIds, row.RequiredDocumentId)))
			.ToLookup(row => (row.VehicleId, row.RequiredDocumentId));
		var rows = new List<(object?[] Row, string Status)>();
		foreach (var vehicle in vehicles.Values.OrderBy(vehicle => vehicle.VehicleNo))
		{
			var recorded = VehicleCompliance(compliance[vehicle.Id].FirstOrDefault());
			foreach (var definition in definitions.OrderBy(definition => definition.Name))
			{
				var evidence = recorded.FirstOrDefault(document => document.Name == ComplianceCategory(definition.Name));
				Add(definition.Id, definition.Name, definition.IsRequired, evidence, uploads[(vehicle.Id, definition.Id)].Any());
			}
			foreach (var evidence in recorded.Where(document => !definitions.Any(definition => ComplianceCategory(definition.Name) == document.Name)))
				Add(null, evidence.Name, null, evidence, false);

			void Add(Guid? id, string name, bool? required, ComplianceDocument? evidence, bool uploaded)
			{
				if (!MatchesDocument(input.DocumentType, id, name) && !Matches(input.DocumentType, evidence?.Name)) return;
				var hasEvidence = uploaded || evidence?.Reference != null || evidence?.Issued != null || evidence?.Expiry != null;
				var status = ExpiryStatus(evidence?.Expiry, hasEvidence, period.AsOf, input.ExpiryDays ?? 30);
				if (Matches(input.Status, status)) rows.Add(([vehicle.VehicleNo, vehicle.RegistrationNo, name,
					required.HasValue ? required.Value ? "Yes" : "No" : null, uploaded ? "Yes" : "No", evidence?.Issued,
					evidence?.Expiry, evidence?.Expiry.HasValue == true ? DateOnly.FromDateTime(evidence.Expiry.Value).DayNumber - period.AsOf.DayNumber : null, status], status));
			}
		}
		return Report(["Vehicle no.", "Registration no.", "Document", "Required", "File on record", "Issue date", "Expiry date", "Days to expiry", "Status"],
			rows.Select(row => row.Row), summary: new() { ["Expired"] = rows.Count(row => row.Status == "Expired"),
				["Expiring soon"] = rows.Count(row => row.Status == "Expiring Soon"), ["Missing"] = rows.Count(row => row.Status == "Missing") });
	}

	private async Task<TransportReportPreviewDto> VehicleMaintenanceAsync(TransportReportRequestDto input, ReportPeriod period, Dictionary<Guid, TransportVehicle> vehicles)
	{
		var tenantId = CurrentTenant.Id;
		var ids = vehicles.Keys.ToArray();
		var records = await LoadAsync<TransportVehicleMaintenanceRecord>(row => row.TenantId == tenantId &&
			row.AcademicYearId == input.AcademicYearId && Enumerable.Contains(ids, row.VehicleId));
		var latest = records.GroupBy(row => (row.VehicleId, row.ServiceType)).Select(group => group.OrderByDescending(row => row.ServiceDate)
			.ThenByDescending(row => row.CreationTime).First().Id).ToHashSet();
		var selected = records.Where(row => Within(row.ServiceDate, period)).Select(row => new
		{
			Record = row, Status = !latest.Contains(row.Id) ? "Recorded" : row.NextServiceDate == null ? "No next service" :
				DateOnly.FromDateTime(row.NextServiceDate.Value) < period.Today ? "Overdue" : "Upcoming"
		}).Where(row => Matches(input.Status, row.Status)).OrderByDescending(row => row.Record.ServiceDate).ToArray();
		return Report(["Vehicle no.", "Registration no.", "Service type", "Service date", "Next service", "Provider", "Recorded cost (INR)", "Status"],
			selected.Select(row => new object?[] { vehicles[row.Record.VehicleId].VehicleNo, vehicles[row.Record.VehicleId].RegistrationNo,
				row.Record.ServiceType, row.Record.ServiceDate, row.Record.NextServiceDate, row.Record.Provider, row.Record.Cost, row.Status }),
			summary: new() { ["Service records"] = selected.Length, ["Known recorded cost (INR)"] = selected.Sum(row => row.Record.Cost ?? 0),
				["Cost unavailable"] = selected.Count(row => !row.Record.Cost.HasValue) });
	}

	private async Task<TransportReportPreviewDto> ReadStaffAsync(TransportReportRequestDto input, ReportPeriod period)
	{
		var tenantId = CurrentTenant.Id;
		var staff = await LoadAsync<TransportStaff>(person => person.TenantId == tenantId && person.AcademicYearId == input.AcademicYearId &&
			(!input.StaffId.HasValue || input.StaffId == person.Id));
		var employees = await LoadScopedEmployeesAsync(staff.Select(person => person.EmployeeId).Distinct().ToArray());
		var visible = staff.Where(person => employees.ContainsKey(person.EmployeeId)).OrderBy(person => employees[person.EmployeeId].EmployeeName).ToArray();
		if (input.ReportType == "StaffDocuments") return await StaffDocumentsAsync(input, period, visible, employees);
		var routes = await LoadRoutesAsync(input, withFleet: false);
		var selected = visible.Where(person => Matches(input.Status, person.Status.ToString())).ToArray();
		var report = Report(["Employee code", "Employee", "Transport role", "Experience (years)", "Assigned routes", "Licence expiry", "Status"],
			selected.Select(person => new object?[] { employees[person.EmployeeId].EmployeeCode, employees[person.EmployeeId].EmployeeName, person.Role,
				person.ExperienceYears, JoinNames(routes.Trips.Where(trip => IsPublished(trip, routes) &&
					(trip.DriverStaffId == person.Id || trip.AttendantStaffId == person.Id)).Select(trip => routes.Routes.GetValueOrDefault(trip.RouteId)?.RouteName)),
				person.LicenseExpiryDate, person.Status }));
		report.EmployeeIds = selected.Select(person => person.EmployeeId).Distinct().ToArray();
		return report;
	}

	private async Task<TransportReportPreviewDto> StaffDocumentsAsync(TransportReportRequestDto input, ReportPeriod period, TransportStaff[] staff,
		Dictionary<Guid, Employee> employees)
	{
		var definitions = await staffDocumentPolicy.GetDefinitionsAsync();
		var tenantId = CurrentTenant.Id;
		var employeeIds = employees.Keys.ToArray();
		var documents = await AsyncExecuter.ToListAsync((await Repository<Employee>().GetQueryableAsync()).Where(employee =>
			employee.TenantId == tenantId && Enumerable.Contains(employeeIds, employee.Id))
			.SelectMany(employee => employee.Documents)
			.Where(document => document.TenantId == tenantId)
			.Select(document => new { document.EmployeeId, document.DocumentNameId }));
		var files = documents.ToLookup(document => (document.EmployeeId, document.DocumentNameId));
		var rows = new List<(object?[] Row, string Status, Guid EmployeeId)>();
		foreach (var person in staff)
		{
			var settings = definitions.ForRole(person.Role);
			if (person.Role == TransportStaffRole.Driver)
			{
				var licence = settings.FirstOrDefault(setting => setting.DocumentName.Contains("licen", StringComparison.OrdinalIgnoreCase));
				var onFile = licence != null && files[(person.EmployeeId, licence.Id)].Any();
				Add(licence?.Id, "Driving licence", person.LicenseExpiryDate, onFile, onFile || !string.IsNullOrWhiteSpace(person.LicenseNo));
			}
			foreach (var setting in settings.Where(setting => person.Role != TransportStaffRole.Driver ||
				!setting.DocumentName.Contains("licen", StringComparison.OrdinalIgnoreCase)))
			{
				var uploaded = files[(person.EmployeeId, setting.Id)].Any();
				Add(setting.Id, setting.DocumentName, null, uploaded, uploaded);
			}

			void Add(Guid? id, string name, DateTime? expiry, bool onFile, bool hasEvidence)
			{
				var status = ExpiryStatus(expiry, hasEvidence, period.AsOf, input.ExpiryDays ?? 30);
				if (!MatchesDocument(input.DocumentType, id, name) || !Matches(input.Status, status)) return;
				var employee = employees[person.EmployeeId];
				rows.Add(([employee.EmployeeCode, employee.EmployeeName, person.Role, name, onFile ? "Yes" : "No", expiry,
					expiry.HasValue ? DateOnly.FromDateTime(expiry.Value).DayNumber - period.AsOf.DayNumber : null, status], status, person.EmployeeId));
			}
		}
		var report = Report(["Employee code", "Employee", "Role", "Document", "File on record", "Expiry date", "Days to expiry", "Status"],
			rows.Select(row => row.Row), summary: new() { ["Expired"] = rows.Count(row => row.Status == "Expired"),
				["Expiring soon"] = rows.Count(row => row.Status == "Expiring Soon"), ["Missing"] = rows.Count(row => row.Status == "Missing") });
		report.EmployeeIds = rows.Select(row => row.EmployeeId).Distinct().ToArray();
		return report;
	}
}
