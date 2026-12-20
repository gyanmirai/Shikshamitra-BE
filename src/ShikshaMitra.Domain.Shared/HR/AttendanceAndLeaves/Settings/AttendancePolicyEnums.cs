namespace ShikshaMitra.HR.AttendanceAndLeaves.Settings;

public enum AttendanceHolidayWorkBehavior
{
	Paid = 0,
	CompOff = 1,
	OvertimePayout = 2,
	NoBenefit = 3,
	Both = 4,
}

public enum AttendanceMissingPunchBehavior
{
	MarkAbsent = 0,
	MarkHalfDay = 1,
	RequiresReview = 2,
}

public enum AttendanceOvertimeRate
{
	OnePointFiveX = 0,
	TwoX = 1,
	Flat = 2,
}

public enum AttendancePenaltyType
{
	None = 0,
	DeductHalfDay = 1,
	DeductFullDay = 2,
	Warning = 3,
	SalaryDeduction = 4,
}

public enum AttendanceWeeklyOffPattern
{
	Sunday = 0,
	SaturdaySunday = 1,
	Custom = 2,
}
