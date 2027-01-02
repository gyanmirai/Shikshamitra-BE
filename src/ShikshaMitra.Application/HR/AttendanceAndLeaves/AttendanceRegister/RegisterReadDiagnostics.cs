using System.Diagnostics;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

// These are ordered boundaries in one sequential grouped read. Never emit
// identifiers, grant results, query text or employee and payroll data.
public enum RegisterPhase
{
	Entry, Scope, Roster, Shared, Candidates, Calendar, Punches, Capture, Locks,
	Groups, Labels, Leave, Shifts, Zone, Enrich, Map
}

public static class RegisterReadDiagnostics
{
	public const string SourceName = "ShikshaMitra.AttendanceRegister";
	public const string Checkpoint = SourceName + ".Checkpoint";
	private static readonly DiagnosticListener Listener = new(SourceName);

	public static void Mark(RegisterPhase phase)
	{
		if (Listener.IsEnabled(Checkpoint))
			Listener.Write(Checkpoint, phase);
	}
}
