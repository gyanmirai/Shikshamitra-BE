namespace ShikshaMitra.Communication.Notifications;

public static class TransportNotificationEventKeys
{
	public const string Submitted = "Transport.Request.Submitted";
	public const string ReviewRequested = "Transport.Request.ReviewRequested";
	public const string Approved = "Transport.Request.Approved";
	public const string Rejected = "Transport.Request.Rejected";
	public const string OnHold = "Transport.Request.OnHold";
	public const string Cancelled = "Transport.Request.Cancelled";
	public const string CancellationSubmitted = "Transport.Cancellation.Submitted";
	public const string CancellationReviewRequested = "Transport.Cancellation.ReviewRequested";
	public const string CancellationApproved = "Transport.Cancellation.Approved";
	public const string CancellationRejected = "Transport.Cancellation.Rejected";
	public const string CancellationOnHold = "Transport.Cancellation.OnHold";
	public const string CancellationWithdrawn = "Transport.Cancellation.Withdrawn";
	public const string RouteAssigned = "Transport.Member.RouteAssigned";
	public const string StopChanged = "Transport.Member.StopChanged";
	public const string MembershipActivated = "Transport.Member.Activated";
	public const string MembershipEnded = "Transport.Member.Deactivated";
	public const string RouteCreated = "Transport.Route.Created";
	public const string RoutePublished = "Transport.Route.Published";
	public const string StopCreated = "Transport.Stop.Created";
	public const string RouteStopAdded = "Transport.Route.StopAdded";
	public const string DriverAssigned = "Transport.Route.DriverAssigned";
	public const string ConductorAssigned = "Transport.Route.ConductorAssigned";
	public const string StaffAdded = "Transport.Staff.Added";
	public const string VehicleRegistered = "Transport.Vehicle.Registered";
	public const string MaintenanceRecorded = "Transport.Vehicle.MaintenanceRecorded";
	public const string ComplianceExpiring = "Transport.Vehicle.ComplianceExpiring";
	public const string ComplianceExpired = "Transport.Vehicle.ComplianceExpired";
	public const string Boarded = "Transport.Attendance.Boarded";
	public const string DroppedOff = "Transport.Attendance.DroppedOff";
	public const string DidNotRide = "Transport.Attendance.DidNotRide";
	public const string AttendanceCorrected = "Transport.Attendance.Corrected";
	public const string FeeApplied = "Transport.Fee.Applied";
	public const string FeeActionRequired = "Transport.Fee.ActionRequired";

	public const string Source = "Transport.Request";
	public const string MemberSource = "Transport.Member";
	public const string RequestReviewSource = "Transport.RequestReview";
	public const string RouteSource = "Transport.Route";
	public const string StopSource = "Transport.Stop";
	public const string RouteStopSource = "Transport.RouteStop";
	public const string AssignmentSource = "Transport.RouteAssignment";
	public const string MaintenanceSource = "Transport.VehicleMaintenance";
	public const string StaffSource = "Transport.Staff";
	public const string VehicleSource = "Transport.Vehicle";
	public const string ComplianceSource = "Transport.VehicleCompliance";
	public const string AttendanceSource = "Transport.Attendance";
	public const string FeeSource = "Transport.Fee";
	public const string FeeReviewSource = "Transport.FeeReview";
	public const string Driver = "AssignedDriver";
	public const string Conductor = "AssignedConductor";
	public const string Staff = "TransportStaff";
	public const string Office = "TransportOffice";

	public static string? SourceFor(string? key) => key switch
	{
		Submitted or Approved or Rejected or OnHold or Cancelled or RouteAssigned or StopChanged or
			CancellationSubmitted or CancellationApproved or CancellationRejected or CancellationOnHold or CancellationWithdrawn => Source,
		ReviewRequested or CancellationReviewRequested => RequestReviewSource,
		MembershipActivated or MembershipEnded => MemberSource,
		RouteCreated or RoutePublished => RouteSource,
		StopCreated => StopSource,
		RouteStopAdded => RouteStopSource,
		DriverAssigned or ConductorAssigned => AssignmentSource,
		MaintenanceRecorded => MaintenanceSource,
		StaffAdded => StaffSource,
		VehicleRegistered => VehicleSource,
		ComplianceExpiring or ComplianceExpired => ComplianceSource,
		Boarded or DroppedOff or DidNotRide or AttendanceCorrected => AttendanceSource,
		FeeApplied => FeeSource,
		FeeActionRequired => FeeReviewSource,
		_ => null
	};

	public static string? StaffSelector(string? key) => key switch
	{
		DriverAssigned or MaintenanceRecorded or RouteStopAdded => Driver,
		ConductorAssigned => Conductor,
		StaffAdded => Staff,
		ReviewRequested or CancellationReviewRequested or RouteCreated or RoutePublished or StopCreated or VehicleRegistered or ComplianceExpiring or ComplianceExpired or FeeActionRequired => Office,
		_ => null
	};

	public static bool Contains(string? key) => SourceFor(key) != null;
	public static bool IsStaffEvent(string? key) => StaffSelector(key) != null;
	public static bool IsGuardianSource(string? source) => source is Source or MemberSource or AttendanceSource or FeeSource;
	public static bool SupportsStudentAccount(string? key) => SourceFor(key) is Source or MemberSource or AttendanceSource;
	public static bool IsStaffSource(string? source) => source is AssignmentSource or MaintenanceSource or RouteSource or StopSource or
		RouteStopSource or StaffSource or VehicleSource or ComplianceSource or FeeReviewSource or RequestReviewSource;
}
