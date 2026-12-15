namespace ShikshaMitra.Communication.Notifications;

public static class StudentNotificationEventKeys
{
	public const string AttendanceSource = "Student.Attendance";
	public const string LeaveSource = "Student.Leave";
	public const string RegisterSource = "Student.AttendanceRegister";
	public const string DigestSource = "Student.AttendanceDigest";
	public const string LowAttendanceDigest = "Student.Attendance.LowAttendanceDigest";
	public const string RegisterUnsubmitted = "Student.Attendance.RegisterUnsubmitted";
	public const string AbsenceRecorded = "Student.Attendance.AbsenceRecorded";
	public const string AbsenceUpdated = "Student.Attendance.AbsenceUpdated";
	public const string LeaveApproved = "Student.Attendance.LeaveApproved";
	public const string LeaveRejected = "Student.Attendance.LeaveRejected";
	public const string ParentRegistrationSource = "Student.Admissions.ParentRegistration";
	public const string OnboardingCaseSource = "Student.Onboarding.Case";
	public const string OnboardingLoginDeliverySource = "Student.Onboarding.LoginDelivery";
	public const string ParentRegistrationReadyForReview = "Student.Admissions.ParentRegistrationReadyForReview";
	public const string OnboardingCaseReady = "Student.Onboarding.CaseReady";
	public const string OnboardingLoginDeliveryFailed = "Student.Onboarding.LoginDeliveryFailed";

	public static bool IsFixedStaffDue(string eventKey) => eventKey is RegisterUnsubmitted or LowAttendanceDigest;

	public static bool IsSource(string sourceType) => sourceType is AttendanceSource or LeaveSource;
	public static bool IsLifecycleEvent(string eventKey) => eventKey is ParentRegistrationReadyForReview or OnboardingCaseReady or OnboardingLoginDeliveryFailed;
}
