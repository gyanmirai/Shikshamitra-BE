namespace ShikshaMitra.Communication.Notifications;

public static class TransportNotificationEventKeys
{
	public const string Approved = "Transport.Request.Approved";
	public const string Rejected = "Transport.Request.Rejected";
	public const string Source = "Transport.Request";
	public const string DriverAssigned = "Transport.Route.DriverAssigned";
	public const string MaintenanceRecorded = "Transport.Vehicle.MaintenanceRecorded";
	public const string AssignmentSource = "Transport.RouteAssignment";
	public const string MaintenanceSource = "Transport.VehicleMaintenance";
	public const string Driver = "AssignedDriver";

	public static bool Contains(string? key) => key is Approved or Rejected or DriverAssigned or MaintenanceRecorded;
	public static bool IsStaffEvent(string? key) => key is DriverAssigned or MaintenanceRecorded;
	public static bool IsStaffSource(string? source) => source is AssignmentSource or MaintenanceSource;
}
