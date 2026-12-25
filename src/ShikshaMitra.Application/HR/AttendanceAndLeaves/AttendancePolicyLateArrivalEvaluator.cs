using ShikshaMitra.HR.WorkShifts;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.TenantSettings;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

internal sealed record AttendanceLateReadBatch(
	ILookup<Guid, EmployeeAttendance> Rows,
	ILookup<Guid, EmployeeShiftAssignment> Shifts);

public class AttendancePolicyLateArrivalEvaluator(IAbpLazyServiceProvider services)
	: ITransientDependency
{
	internal async Task<EmployeeAttendanceStatusType> EvaluateAsync(
		Guid employeeId,
		DateOnly attendanceDate,
		AttendancePolicy policy,
		EmployeeWorkShift shift,
		DateTimeOffset timeIn,
		EmployeeAttendanceStatusType evaluatedStatus,
		List<string> warnings,
		IReadOnlyCollection<AttendancePolicyEvaluationPunchContext>? currentMonthPunchContext,
		CancellationToken cancellationToken,
		TimeOnly? schoolLocalArrival = null,
		TimeOnly? expectedWorkStart = null,
		Lazy<Task<AttendanceLateReadBatch>>? history = null)
	{
		var comparisonClock = schoolLocalArrival?.ToTimeSpan() ?? timeIn.UtcDateTime.TimeOfDay;
		var lateMinutes = (comparisonClock - (expectedWorkStart ?? shift.StartTime).ToTimeSpan()).TotalMinutes;
		if (lateMinutes <= policy.GraceTime)
		{
			return evaluatedStatus;
		}

		var monthlyLateCount = await CountMonthlyLateArrivalsAsync(
			employeeId,
			attendanceDate,
			policy.GraceTime,
			currentMonthPunchContext,
			cancellationToken, history is null ? null : await history.Value) + 1;
		var effectiveTrigger = Trigger(policy);
		var penaltyStatus = PenaltyStatus(policy);

		if (policy.PenaltyType == AttendancePenaltyType.None)
		{
			warnings.Add(AttendancePolicyWorkedTimeWarningBuilder.BuildLateArrivalNoPenaltyWarning(lateMinutes, policy.GraceTime, monthlyLateCount));
			return evaluatedStatus;
		}

		if (monthlyLateCount < effectiveTrigger)
		{
			warnings.Add(AttendancePolicyWorkedTimeWarningBuilder.BuildLateArrivalBelowTriggerWarning(lateMinutes, policy.GraceTime, monthlyLateCount, effectiveTrigger));
			return evaluatedStatus;
		}

		if (policy.PenaltyType == AttendancePenaltyType.Warning)
		{
			warnings.Add(AttendancePolicyWorkedTimeWarningBuilder.BuildLateArrivalWarningActionWarning(lateMinutes, policy.GraceTime, monthlyLateCount, effectiveTrigger));
			return evaluatedStatus;
		}

		if (policy.PenaltyType == AttendancePenaltyType.SalaryDeduction)
		{
			warnings.Add(AttendancePolicyWorkedTimeWarningBuilder.BuildLateArrivalSalaryDeductionWarning(lateMinutes, policy.GraceTime, monthlyLateCount, effectiveTrigger));
			return evaluatedStatus;
		}

		if (!penaltyStatus.HasValue)
		{
			warnings.Add(AttendancePolicyWorkedTimeWarningBuilder.BuildLateArrivalNoPenaltyWarning(lateMinutes, policy.GraceTime, monthlyLateCount));
			return evaluatedStatus;
		}

		var statusPenalty = penaltyStatus.Value;
		if (GetStatusSeverity(statusPenalty) <= GetStatusSeverity(evaluatedStatus))
		{
			warnings.Add(AttendancePolicyWorkedTimeWarningBuilder.BuildLateArrivalAlreadyDowngradedWarning(
				lateMinutes,
				policy.GraceTime,
				monthlyLateCount,
				effectiveTrigger,
				evaluatedStatus));
			return evaluatedStatus;
		}

		if (monthlyLateCount >= effectiveTrigger)
		{
			warnings.Add(AttendancePolicyWorkedTimeWarningBuilder.BuildLateArrivalPenaltyWarning(
				statusPenalty,
				lateMinutes,
				policy.GraceTime,
				monthlyLateCount,
				effectiveTrigger));
			return statusPenalty;
		}

		return evaluatedStatus;
	}

	private async Task<int> CountMonthlyLateArrivalsAsync(
		Guid employeeId,
		DateOnly attendanceDate,
		int graceTime,
		IReadOnlyCollection<AttendancePolicyEvaluationPunchContext>? currentMonthPunchContext,
		CancellationToken cancellationToken,
		AttendanceLateReadBatch? batch)
	{
		var history = await ReadPriorEvidenceAsync(employeeId, attendanceDate, currentMonthPunchContext, cancellationToken, batch);
		return history.Count(day => day.Clock is TimeOnly arrival && day.Expected is TimeOnly start &&
			ExceedsGrace(arrival, start, graceTime));
	}

	internal static TimeOnly? ArrivalClock(TimeOnly? schoolClock, DateTimeOffset? legacy) =>
		schoolClock ?? (legacy.HasValue ? TimeOnly.FromDateTime(legacy.Value.UtcDateTime) : null);

	internal static bool ExceedsGrace(TimeOnly arrival, TimeOnly start, int graceMinutes) =>
		(arrival.ToTimeSpan() - start.ToTimeSpan()).TotalMinutes > graceMinutes;

	internal async Task<IReadOnlyList<AttendancePriorLateEvidence>> ReadPriorEvidenceAsync(
		Guid employeeId, DateOnly attendanceDate, IReadOnlyCollection<AttendancePolicyEvaluationPunchContext>? currentMonthPunchContext,
		CancellationToken cancellationToken = default, AttendanceLateReadBatch? batch = null)
	{
		var monthStart = new DateOnly(attendanceDate.Year, attendanceDate.Month, 1);
		var rows = batch?.Rows[employeeId] ??
			await services.LazyGetRequiredService<IEmployeeAttendanceRepository>().GetListAsync(
				x => x.EmployeeId == employeeId &&
					x.AttendanceDate >= monthStart &&
					x.AttendanceDate < attendanceDate &&
					(x.TimeIn.HasValue || x.SchoolLocalTimeIn.HasValue),
				cancellationToken: cancellationToken);

		await services.LazyGetRequiredService<StaffHolidayReader>().MarkEndedHolidayWorkAsync(rows);

		var currentBatchPunches = currentMonthPunchContext?
			.Where(x => x.AttendanceDate >= monthStart && x.AttendanceDate < attendanceDate)
			.ToList() ?? [];
		var currentBatchDates = currentBatchPunches
			.Select(x => x.AttendanceDate)
			.ToHashSet();
		var assignments = batch?.Shifts[employeeId] ??
			await services.LazyGetRequiredService<EmployeeShiftResolver>().LoadAsync([employeeId], monthStart, attendanceDate);
		AttendancePriorLateEvidence ToEvidence(AttendancePolicyEvaluationPunchContext punch)
		{
			if (punch.SchoolLocalArrival is TimeOnly arrival && punch.AcceptedExpectedStart is TimeOnly start)
				return new(punch.AttendanceDate, arrival, start);
			if (punch.TimeIn is not DateTimeOffset timestamp) return new(punch.AttendanceDate, null, null);
			var assignment = assignments.SingleOrDefault(x => x.Covers(punch.AttendanceDate))
				?? throw new Volo.Abp.BusinessException(HRErrorCodes.ShiftAssignmentMissing, "An earlier attendance date has no work shift assignment.");
			return new(punch.AttendanceDate, ArrivalClock(punch.SchoolLocalArrival, timestamp), assignment.StartTime);
		}
		return rows.Where(row => !currentBatchDates.Contains(row.AttendanceDate))
			.Select(AttendancePolicyEvaluationPunchContext.From).Concat(currentBatchPunches)
			.OrderBy(punch => punch.AttendanceDate).Select(ToEvidence).ToList();
	}

	internal static int Trigger(AttendancePolicy policy) =>
		Math.Max(policy.MaxLateAllowedPerMonth + 1, Math.Max(1, policy.PenaltyCountThreshold));

	internal static EmployeeAttendanceStatusType? PenaltyStatus(AttendancePolicy policy) => policy.PenaltyType switch
	{
		AttendancePenaltyType.DeductHalfDay => EmployeeAttendanceStatusType.HalfDayLeave,
		AttendancePenaltyType.DeductFullDay => EmployeeAttendanceStatusType.FullDayLeave,
		_ => null
	};

	internal static int GetStatusSeverity(EmployeeAttendanceStatusType status) => status switch
	{
		EmployeeAttendanceStatusType.FullDayLeave => 3,
		EmployeeAttendanceStatusType.HalfDayLeave => 2,
		EmployeeAttendanceStatusType.Present => 1,
		_ => 0
	};
}

internal sealed record AttendancePriorLateEvidence(DateOnly Date, TimeOnly? Clock, TimeOnly? Expected);
