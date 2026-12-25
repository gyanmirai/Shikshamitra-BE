using System;
using ShikshaMitra.HR.AttendanceAndLeaves.LeaveManagementInfo;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

internal static partial class LeaveManagementProjection
{
	public static LeaveEarlyReturnDto ToEarlyReturnDto(EmployeeLeaveEarlyReturn record, Guid? currentUserId) => new()
	{
		LeaveId = record.EmployeeLeaveId,
		PreviousEndDate = record.PreviousEndDate,
		ReturnDate = record.ReturnDate,
		Reason = record.Reason,
		RestoredUnits = record.RestoredUnits,
		CreditUnits = record.CreditUnits,
		CreditStatus = record.CreditStatus.ToString(),
		RecordedByCurrentUser = record.RecordedBy == currentUserId,
		DecisionRemarks = record.DecisionRemarks
	};
}
