using System;
using Volo.Abp;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public partial class EmployeeLeave
{
	internal EmployeeLeave EndEarly(DateOnly lastDay, decimal approvedLeaveUnits, decimal pendingCreditUnits)
	{
		if (Status != EmployeeLeaveStatusType.Approved)
			throw new BusinessException(HRErrorCodes.LeaveCannotActOnLeaveState);
		if (lastDay < StartDateOnly || lastDay > EndDateOnly)
			throw new BusinessException(HRErrorCodes.LeaveEarlyReturnDateInvalid);
		if (PendingCreditUnits > 0m || CreditedLeaveUnits > 0m)
			throw new BusinessException(HRErrorCodes.LeaveCreditAlreadyRecorded);

		EndDateOnly = lastDay;
		EndDate = new DateTimeOffset(lastDay.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
		ApprovedLeaveUnits = approvedLeaveUnits;
		PendingCreditUnits = pendingCreditUnits;
		return this;
	}

	internal EmployeeLeave DecideCredit(bool approve)
	{
		if (Status != EmployeeLeaveStatusType.Approved || PendingCreditUnits <= 0m)
			throw new BusinessException(HRErrorCodes.LeaveCreditNotPending);

		if (approve)
		{
			ApprovedLeaveUnits -= PendingCreditUnits;
			CreditedLeaveUnits = PendingCreditUnits;
		}

		PendingCreditUnits = 0m;
		return this;
	}
}
