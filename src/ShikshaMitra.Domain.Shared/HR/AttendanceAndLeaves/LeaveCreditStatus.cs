namespace ShikshaMitra.HR.AttendanceAndLeaves;

public enum LeaveCreditStatus
{
	NotRequired = 0,
	Pending = 1,
	Approved = 2,
	Declined = 3,

	/// <summary>The exit behind the credit was changed or undone, so the days count as leave again.</summary>
	Reversed = 4
}
