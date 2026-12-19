namespace ShikshaMitra.HR.AttendanceAndLeaves.Settings;

public enum AccrualRate
{
	Yearly = 0,
	Monthly = 1,
	Quarterly = 2,
}

public enum LeaveAccrualPolicyType
{
	Monthly = 0,
	Yearly = 1,
}

public enum LeaveEncashmentTiming
{
	NextPayroll = 0,
	EndOfYear = 1,
}

public enum LeaveEntitlementMode
{
	Limited = 0,
	Unlimited = 1
}

public enum LeavePaidType
{
	Paid = 0,
	Unpaid = 1
}
