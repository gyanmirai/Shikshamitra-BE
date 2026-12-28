using System;
using ShikshaMitra.Common;
using Volo.Abp;

namespace ShikshaMitra.HR.Employees;

public partial class Employee
{
	public Common.EmployeeStatusType? StatusBeforeExit { get; private set; }
	public DateOnly? StatusDateBeforeExit { get; private set; }

	/// <summary>First day of the one month after the exit whose payroll carries final dues, when the exit month was already locked.</summary>
	public DateOnly? FinalPayMonth { get; private set; }

	public void SetFinalPayMonth(DateOnly? month)
	{
		if (month is { } value && (!IsExit(EmployeeStatusType) || StatusEffectiveDate is not { } lastDay || value.Day != 1 || value <= lastDay))
			throw new BusinessException(HRErrorCodes.FinalSettlementRequiresExit);
		FinalPayMonth = month;
	}

	private static bool IsExit(Common.EmployeeStatusType? status) =>
		status is Common.EmployeeStatusType.Left or Common.EmployeeStatusType.Retired;

	private void RememberStatusBeforeExit(Common.EmployeeStatusType next)
	{
		if (!IsExit(next) || IsExit(EmployeeStatusType)) return;
		StatusBeforeExit = EmployeeStatusType;
		StatusDateBeforeExit = StatusEffectiveDate;
	}

	internal void EnsureExitCanBeCorrected()
	{
		if (!IsExit(EmployeeStatusType) || StatusEffectiveDate is null)
			throw new BusinessException(HRErrorCodes.ExitCorrectionRequiresExit);
		if (HasSubsequentEmployment)
			throw new BusinessException(HRErrorCodes.ExitCorrectionAfterRehire);
	}

	internal void CorrectLastDay(DateOnly lastDay)
	{
		EnsureExitCanBeCorrected();
		if (lastDay < EmployeeLifecycleEligibility.GetEffectiveEmploymentStartDate(this))
			throw new BusinessException(HRErrorCodes.EmployeeStatusEffectiveDateBeforeJoining);
		StatusEffectiveDate = lastDay;
	}

	internal void UndoExit(string reason, DateTimeOffset changedAt)
	{
		EnsureExitCanBeCorrected();
		// Someone who left before activation goes back to waiting for it.
		UpdateEmployeeStatus(StatusBeforeExit ?? Common.EmployeeStatusType.Active, reason,
			StatusDateBeforeExit ?? StatusEffectiveDate, changedAt);
	}
}
