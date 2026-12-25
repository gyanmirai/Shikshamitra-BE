using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

/// <summary>How leave after a last working day is handled.</summary>
internal enum ExitLeaveAction
{
	Cancel,
	Shorten,

	/// <summary>Payroll already used the days, so a second person decides whether they return to the balance.</summary>
	CreditReview,

	/// <summary>The leave year is settled or an earlier credit exists, so the record stays as it is.</summary>
	Unchanged
}

internal sealed record ExitLeavePlan(EmployeeLeave Leave, ExitLeaveAction Action);

public partial class LeaveEarlyReturnService
{
	internal async Task<List<ExitLeavePlan>> PlanExitAsync(Guid employeeId, DateOnly lastDay)
	{
		var affected = await leaves.GetListAsync(x => x.EmployeeId == employeeId && x.EndDateOnly > lastDay &&
			(x.Status == EmployeeLeaveStatusType.Pending || x.Status == EmployeeLeaveStatusType.Reviewed ||
			 x.Status == EmployeeLeaveStatusType.Approved));
		if (affected.Count == 0) return [];
		// Correcting an exit reverses the credits it created, so they do not hold the leave.
		var exitCredits = (await FindExitCreditsAsync(employeeId)).Select(x => x.EmployeeLeaveId).ToHashSet();
		var plans = new List<ExitLeavePlan>(affected.Count);
		foreach (var leave in affected.OrderBy(x => x.StartDateOnly))
			plans.Add(new ExitLeavePlan(leave, await ResolveExitActionAsync(leave, lastDay, exitCredits.Contains(leave.Id))));
		return plans;
	}

	/// <summary>Counts credited days as leave again when the exit behind them is changed or undone. A settled leave year stays as it is.</summary>
	internal async Task ReverseExitCreditsUnderFenceAsync(Guid employeeId)
	{
		foreach (var record in await FindExitCreditsAsync(employeeId))
		{
			var leave = await leaves.GetAsync(record.EmployeeLeaveId);
			if (leave.Status != EmployeeLeaveStatusType.Approved || await validation.IsPaidYearSettledAsync(leave)) continue;
			leaveManager.ReverseCredit(leave, record);
			await leaves.UpdateAsync(leave);
			await earlyReturns.UpdateAsync(record, autoSave: true);
		}
	}

	private Task<List<EmployeeLeaveEarlyReturn>> FindExitCreditsAsync(Guid employeeId) =>
		earlyReturns.GetListAsync(x => x.EmployeeId == employeeId && x.RecordedByExit &&
			(x.CreditStatus == LeaveCreditStatus.Pending || x.CreditStatus == LeaveCreditStatus.Approved));

	internal async Task CloseForExitUnderFenceAsync(Guid employeeId, DateOnly lastDay, string reason)
	{
		foreach (var (leave, action) in await PlanExitAsync(employeeId, lastDay))
		{
			var approved = leave.Status == EmployeeLeaveStatusType.Approved;
			switch (action)
			{
				case ExitLeaveAction.Cancel:
					await leaveManager.CancelAsync(leave, allowApproved: approved);
					if (approved) await payrollReviews.InvalidateLeaveAsync(leave);
					break;
				case ExitLeaveAction.Shorten when !approved:
					leaveManager.ShortenRequest(leave, lastDay);
					await leaves.UpdateAsync(leave);
					break;
				case ExitLeaveAction.Shorten or ExitLeaveAction.CreditReview:
					await ShortenApprovedAsync(leave, FirstReleasedDay(leave, lastDay), reason, recordedByExit: true);
					break;
			}
		}
	}

	private async Task<ExitLeaveAction> ResolveExitActionAsync(EmployeeLeave leave, DateOnly lastDay, bool exitCredit)
	{
		var whole = leave.StartDateOnly > lastDay;
		if (leave.Status != EmployeeLeaveStatusType.Approved)
			return whole ? ExitLeaveAction.Cancel : ExitLeaveAction.Shorten;
		if (!exitCredit && (leave.PendingCreditUnits > 0m || leave.CreditedLeaveUnits > 0m) || await validation.IsPaidYearSettledAsync(leave))
			return ExitLeaveAction.Unchanged;

		var released = FirstReleasedDay(leave, lastDay);
		var locked = await payrollGuard.FindLockedLeaveDaysAsync(leave.EmployeeId, released, leave.EndDateOnly);
		if (locked.OpenBeforeLocked) return ExitLeaveAction.Unchanged;
		if (locked.LastDay is null) return whole ? ExitLeaveAction.Cancel : ExitLeaveAction.Shorten;

		// Nothing changes when the locked days are all days off and no later day can be released.
		return locked.LastDay == leave.EndDateOnly && await CountUnitsAsync(leave, released, leave.EndDateOnly) == 0m
			? ExitLeaveAction.Unchanged
			: ExitLeaveAction.CreditReview;
	}

	private static DateOnly FirstReleasedDay(EmployeeLeave leave, DateOnly lastDay) =>
		leave.StartDateOnly > lastDay ? leave.StartDateOnly : lastDay.AddDays(1);
}
