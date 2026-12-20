using System.Diagnostics;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

public enum PayrollReadCheckpoint
{
	RoutingCompleted,
	AuthenticationCompleted,
	PermissionCheckStarted,
	PermissionIdentityResolved,
	PermissionProvidersChecked,
	AuthorizationCompleted,
	SwaggerMiddlewareCompleted,
	EndpointDispatchStarted,
	MvcActionInvoking,
	ControllerActivated,
	ActionFiltersStarted,
	ActionStarted,
	ServiceStarted,
	AcademicYearResolved,
	StaffScopeResolved,
	PreviewResolved,
	CountRead,
	PageRead,
	DetailsRead,
	StatusRead,
	ActionCompleted
}

public static class PayrollReadDiagnostics
{
	public const string SourceName = "ShikshaMitra.PayrollRead";
	public const string CheckpointEvent = "ShikshaMitra.PayrollRead.Checkpoint";
	private static readonly DiagnosticListener Listener = new(SourceName);

	public static void Mark(PayrollReadCheckpoint checkpoint)
	{
		if (Listener.IsEnabled(CheckpointEvent))
			Listener.Write(CheckpointEvent, checkpoint);
	}
}
