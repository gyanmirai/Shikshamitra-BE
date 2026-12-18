using System;
using System.Collections.Generic;
using System.Linq;
using Volo.Abp;
using T = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Transport;
using F = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Finance;
using H = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR;

namespace ShikshaMitra.Transport;

internal sealed record TransportReportDefinition(TransportReportDefinitionDto Display, bool FullMedium, string[] Permissions);

internal static class TransportReportCriteria
{
	public const string JobPrefix = TransportReportWorkspaceConstants.JobPrefix;
	private const string Routes = "Routes & Stops";
	private const string Students = "Students & Transport Requests";
	private const string Attendance = "Transport Attendance";
	private const string Vehicles = "Vehicle Management";
	private const string Staff = "Transport Staff";
	private const string Fees = "Transport Fees";
	private const string Management = "Management";
	private static readonly string[] ExpiryStatuses = ["Valid", "Expiring Soon", "Expired", "Missing", "No expiry"];

	public static readonly TransportReportDefinition[] Definitions =
	[
		Define("RouteRegister", "Route Register", Routes, "Review routes, service direction, stop coverage and publication status.", "mdi:map-marker-path", ["routeId", "direction", "status"], ["Draft", "Published", "Inactive", "Legacy"], true, T.RouteManagement.View),
		Define("RouteSheet", "Pickup & Drop Route Sheet", Routes, "Print the ordered stops and planned operating schedule for drivers.", "mdi:calendar-clock", ["routeId", "direction", "vehicleId", "staffId"], [], true, T.RouteManagement.View),
		Define("RouteCapacity", "Route Capacity Utilization", Routes, "Compare assigned riders with available seats for each direction.", "mdi:seat-passenger", ["routeId", "direction", "vehicleId", "status", "asOf"], ["Available", "Full", "Over capacity", "Unknown"], true, T.RouteManagement.View, T.ApplicationManagement.View),
		Define("RouteReadiness", "Route Readiness", Routes, "Identify routes requiring scheduling, vehicle or staff attention.", "mdi:clipboard-alert-outline", ["routeId", "direction", "status"], ["Ready", "Needs attention"], true, T.RouteManagement.View),
		Define("StopDistribution", "Stop-wise Student Distribution", Routes, "Review pickup and drop demand by stop and route.", "mdi:bus-stop", ["stopId", "routeId", "zoneId", "asOf"], [], true, T.StopManagement.View, T.ApplicationManagement.View),
		Define("ZoneDemand", "Zone-wise Transport Demand", Routes, "Compare assigned riders and open requests by zone.", "mdi:map-legend", ["zoneId", "asOf"], [], true, T.StopManagement.View, T.ApplicationManagement.View),
		Define("StudentAllocation", "Student Transport Allocation", Students, "Review students, classes, routes and assigned pickup and drop stops.", "mdi:account-school-outline", ["routeId", "stopId", "standardId", "divisionId", "direction", "asOf"], [], false, T.ApplicationManagement.View),
		Define("RequestRegister", "Transport Request Register", Students, "Review request status, waiting days and effective start dates.", "mdi:file-document-outline", ["routeId", "stopId", "standardId", "divisionId", "status", "direction", "from", "to"], ["Pending", "Approved", "Rejected", "Hold", "Cancelled"], false, T.ApplicationManagement.View),
		Define("ClassTransportSummary", "Class-wise Transport Summary", Students, "Compare transport participation with student strength by class and division.", "mdi:school-outline", ["standardId", "divisionId", "asOf"], [], false, T.ApplicationManagement.View),
		Define("DailyAttendance", "Daily Transport Attendance", Attendance, "Review recorded boarding, drop-off and non-rider information.", "mdi:clipboard-check-outline", ["direction", "routeId", "stopId", "from", "to", "status"], ["Boarded", "Dropped off", "Did not ride", "Unmarked"], true, T.Attendance.View),
		Define("AttendanceExceptions", "Attendance Exceptions", Attendance, "Identify unresolved attendance records and rider flags.", "mdi:alert-circle-outline", ["direction", "routeId", "from", "to", "status"], ["Flagged", "Unmarked", "Incomplete drop-off"], true, T.Attendance.View),
		Define("DailyRouteOperations", "Daily Route Operations", Attendance, "Track scheduled, in-progress and completed attendance runs.", "mdi:bus-clock", ["direction", "routeId", "from", "to", "status"], ["Scheduled", "InProgress", "Completed"], true, T.Attendance.View, T.RouteManagement.View),
		Define("VehicleRegister", "Vehicle Register", Vehicles, "Review registered vehicles, ownership, capacity and status.", "mdi:bus", ["vehicleId", "status"], ["Active", "Inactive", "Maintenance"], true, T.VehicleManagement.View),
		Define("VehicleDocuments", "Vehicle Documents & Expiry", Vehicles, "Find missing documents and upcoming renewal dates.", "mdi:file-document-check-outline", ["vehicleId", "documentType", "status", "expiryDays", "asOf"], ExpiryStatuses, true, T.VehicleManagement.View),
		Define("VehicleMaintenance", "Maintenance & Service History", Vehicles, "Review recorded service, next service dates and recorded cost.", "mdi:wrench-outline", ["vehicleId", "from", "to", "status"], ["Overdue", "Upcoming", "Recorded", "No next service"], true, T.VehicleManagement.View),
		Define("VehicleAvailability", "Vehicle Availability", Vehicles, "Review currently assigned and available vehicles, including maintenance status.", "mdi:car-clock", ["vehicleId", "status"], ["Assigned", "Unassigned", "Inactive", "Maintenance"], true, T.VehicleManagement.View),
		Define("StaffRegister", "Driver & Conductor Register", Staff, "Review transport staff and current deployment.", "mdi:account-tie-outline", ["staffId", "status"], ["Active", "OnLeave", "Inactive"], true, T.TransportStaffManagement.View, H.Employee_EmployeeList.View),
		Define("StaffDocuments", "Licence & Staff Documents", Staff, "Review licence renewal dates and configured HR document availability.", "mdi:card-account-details-outline", ["staffId", "documentType", "status", "expiryDays", "asOf"], ExpiryStatuses, true, T.TransportStaffManagement.View),
		Define("PricingCoverage", "Pricing Coverage", Fees, "Review the effective pricing model and route stop fare coverage.", "mdi:cash-multiple", ["routeId", "stopId", "asOf", "status"], ["Configured", "FarePending"], true, T.Settings_FeeConfiguration.View, T.RouteManagement.View, T.StopManagement.View),
		Define("FinanceSyncStatus", "Finance Fee Sync Status", Fees, "Review fee synchronization for approved student transport requests.", "mdi:sync", ["routeId", "stopId", "standardId", "divisionId", "from", "to", "status"], ["Applied", "ActionRequired", "Pending", "FarePending"], false, T.ApplicationManagement.View, F.Fees_StructureAssign.View),
		Define("StudentFareRegister", "Student Transport Fare Register", Fees, "Review approved fare snapshots and effective assignments.", "mdi:cash-check", ["routeId", "stopId", "standardId", "divisionId", "asOf", "status"], ["Active", "Scheduled", "Ended"], false, T.ApplicationManagement.View, F.Fees_StructureAssign.View),
		Define("FeeCollection", "Transport Fee Collection & Outstanding", Fees, "Review canonical Finance dues, collections and outstanding amounts by due date.", "mdi:currency-inr", ["standardId", "divisionId", "from", "to", "status"], ["Pending", "Partial", "Paid", "Overdue", "InReconciliation", "Cancelled"], false, F.Fees_FeeCollections.View),
		Define("MonthlySummary", "Monthly Transport Summary", Management, "Review transport requests, utilization, recorded attendance and operational readiness.", "mdi:chart-box-outline", ["from", "to"], [], true, T.RouteManagement.View, T.StopManagement.View, T.ApplicationManagement.View, T.Attendance.View, T.VehicleManagement.View, T.TransportStaffManagement.View)
	];

	public static TransportReportDefinition Resolve(string type) => Definitions.FirstOrDefault(item => item.Display.Id == type)
		?? throw Invalid("reportType");

	public static bool IsFeeReport(string type) => Resolve(type).Display.Category == Fees;

	public static BusinessException Invalid(string field) => new BusinessException(TransportErrorCodes.ReportRequestInvalid).WithData("Field", field);

	public static void Normalize(TransportReportRequestDto input, DateOnly first, DateOnly last, DateOnly today)
	{
		var definition = Resolve(input.ReportType).Display;
		input.Format = input.Format?.Trim().ToLowerInvariant() ?? string.Empty;
		if (input.Format is not ("pdf" or "excel")) throw Invalid("format");
		var supplied = new Dictionary<string, bool>
		{
			["routeId"] = input.RouteId.HasValue, ["stopId"] = input.StopId.HasValue,
			["vehicleId"] = input.VehicleId.HasValue, ["staffId"] = input.StaffId.HasValue,
			["standardId"] = input.StandardId.HasValue, ["divisionId"] = input.DivisionId.HasValue,
			["zoneId"] = input.ZoneId != null, ["direction"] = input.Direction != null,
			["status"] = input.Status != null, ["documentType"] = input.DocumentType != null,
			["from"] = input.From.HasValue, ["to"] = input.To.HasValue, ["asOf"] = input.AsOf.HasValue,
			["expiryDays"] = input.ExpiryDays.HasValue
		};
		foreach (var filter in supplied.Where(pair => pair.Value))
			if (!definition.Filters.Contains(filter.Key)) throw Invalid(filter.Key);
		if (input.Direction != null && definition.Directions?.Contains(input.Direction) != true) throw Invalid("direction");
		if (input.Status != null && !definition.Statuses.Contains(input.Status)) throw Invalid("status");
		if (input.ExpiryDays.HasValue && input.ExpiryDays is not (15 or 30 or 60)) throw Invalid("expiryDays");
		if (input.From < first || input.From > last || input.To < first || input.To > last || input.From > input.To) throw Invalid("from");
		if (input.AsOf < first || input.AsOf > last) throw Invalid("asOf");
		var date = today < first ? first : today > last ? last : today;
		if (definition.Filters.Contains("asOf")) input.AsOf ??= date;
		if (definition.Filters.Contains("expiryDays")) input.ExpiryDays ??= 30;
		if (definition.Filters.Contains("from"))
		{
			if (input.ReportType is "DailyAttendance" or "DailyRouteOperations" or "AttendanceExceptions")
			{
				input.From ??= input.To ?? date;
				input.To ??= input.From;
			}
			else if (input.ReportType == "MonthlySummary")
			{
				var anchor = input.From ?? input.To ?? date;
				var startOfMonth = new DateOnly(anchor.Year, anchor.Month, 1);
				var endOfMonth = startOfMonth.AddMonths(1).AddDays(-1);
				input.From ??= startOfMonth < first ? first : startOfMonth;
				input.To ??= endOfMonth > last ? last : endOfMonth;
			}
			else
			{
				input.From ??= first;
				input.To ??= last;
			}
		}
		if (input.From > input.To) throw Invalid("from");
		input.SkipCount = Math.Max(0, input.SkipCount);
		input.MaxResultCount = Math.Clamp(input.MaxResultCount, 1, 100);
	}

	private static TransportReportDefinition Define(string id, string name, string category, string description, string icon,
		string[] filters, string[] statuses, bool fullMedium, params string[] permissions) =>
		new(new(id, name, description, category, icon, filters, statuses, Directions: filters.Contains("direction")
			? id is "RouteRegister" or "StudentAllocation" or "RequestRegister" ? ["Pickup", "Drop", "Both"] : ["Pickup", "Drop"]
			: null), fullMedium, permissions);
}
