namespace ShikshaMitra.HR.ProfessionalManagement;

public enum TeacherPilotMode { Disabled, Synthetic, Live, Paused }
public enum TeacherGoalStatus { Proposed, Agreed, Completed, Deferred }
public enum TeacherCpdStatus { Draft, Submitted, NeedsCorrection, Rejected, Verified, Reversed }
public enum TeacherCpdKind { Attendance, PrescribedContribution }
public enum TeacherCpdMode { InPerson, Online, Blended, Contribution }
public enum TeacherCpdChannel { BoardGovernment, SchoolComplex, LocalOnly }
public enum TeacherCpdDomain { Ethics, KnowledgeAndPractice, ProfessionalGrowth }
public enum SchoolCpdEntryOrigin { LegacyPilot, SchoolRoster, CoordinatorExternal, StaffExternal }

public static class TeacherPilotErrors
{
	public const string InvalidInput = "TeacherPilot:InvalidInput";
	public const string Conflict = "TeacherPilot:Conflict";
	public const string Paused = "TeacherPilot:Paused";
}
