using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.WorkShifts;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using Volo.Abp;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public sealed record AttendanceWorkedTimeEvaluation(
	EmployeeAttendanceStatusType Status,
	IReadOnlyList<string> Warnings);

public sealed record AttendancePolicyEvaluationPunchContext(
	DateOnly AttendanceDate,
	DateTimeOffset? TimeIn,
	TimeOnly? SchoolLocalArrival = null,
	TimeOnly? AcceptedExpectedStart = null)
{
	internal static AttendancePolicyEvaluationPunchContext From(EmployeeAttendance row)
	{
		// Nobody has an expected start on their holiday, so holiday work never counts as a late arrival.
		if (row.IsHolidayWork) return new(row.AttendanceDate, null);
		if (row.AcceptedHalfDayLeaveId is null && row.AcceptedHalfDayCaptureMode is null)
			return new(row.AttendanceDate, row.TimeIn, row.SchoolLocalTimeIn);
		return row.AcceptedHalfDayCaptureMode == AcceptedHalfDayCaptureMode.Timed &&
			row.SchoolLocalTimeIn is TimeOnly arrival && row.SchoolLocalTimeOut > arrival &&
			row.ResolvedPunchInUtc is DateTimeOffset instant && row.ResolvedPunchOutUtc > instant
			? new(row.AttendanceDate, null, arrival, row.AcceptedExpectedWorkStart)
			: new(row.AttendanceDate, null);
	}

	internal static AttendancePolicyEvaluationPunchContext From(DateOnly date, AttendanceImportedPunchFacts facts)
	{
		if (facts.LeaveId is null) return new(date, facts.In.LegacyValue, facts.In.SchoolClock);
		return facts.Mode == AcceptedHalfDayCaptureMode.Timed && facts.In.IsCanonical && facts.Out.IsCanonical
			? new(date, null, facts.In.SchoolClock, facts.WorkStart)
			: new(date, null);
	}
}

public class AttendancePolicyWorkedTimeEvaluator(
	IAbpLazyServiceProvider services,
	AttendancePolicyLateArrivalEvaluator lateArrivalEvaluator)
	: ITransientDependency
{
	public Task<AttendanceWorkedTimeEvaluation> EvaluateAsync(
		Employee employee,
		DateOnly attendanceDate,
		DateTimeOffset? timeIn, DateTimeOffset? timeOut,
		EmployeeAttendanceStatusType requestedStatus,
		IReadOnlyCollection<AttendancePolicyEvaluationPunchContext>? currentMonthPunchContext = null,
		CancellationToken cancellationToken = default,
		TimeOnly? schoolLocalArrival = null, TimeOnly? schoolLocalDeparture = null,
		TimeSpan? canonicalElapsed = null) =>
		EvaluateEntryAsync(null, employee, attendanceDate, timeIn, timeOut, requestedStatus, currentMonthPunchContext,
			cancellationToken, schoolLocalArrival, schoolLocalDeparture, canonicalElapsed);

	internal async Task<AttendanceWorkedTimeEvaluation> EvaluateEntryAsync(
		(HrResolvedPolicies Policies, IReadOnlyDictionary<Guid, EmployeeWorkShift> Shifts,
			Lazy<Task<AttendanceLateReadBatch>> History)? locked,
		IAttendanceEmployee employee,
		DateOnly attendanceDate,
		DateTimeOffset? timeIn, DateTimeOffset? timeOut,
		EmployeeAttendanceStatusType requestedStatus,
		IReadOnlyCollection<AttendancePolicyEvaluationPunchContext>? currentMonthPunchContext = null,
		CancellationToken cancellationToken = default,
		TimeOnly? schoolLocalArrival = null, TimeOnly? schoolLocalDeparture = null,
		TimeSpan? canonicalElapsed = null)
	{
		if (locked is null)
		{
			await services.LazyGetRequiredService<IPayrollInputRevisionStore>().LockAsync();
			await services.LazyGetRequiredService<IEmployeeShiftWriteFence>().LockAsync(employee.Id);
		}
		var hasTimeIn = timeIn.HasValue;
		var hasTimeOut = timeOut.HasValue;

		if (!hasTimeIn && !hasTimeOut)
		{
			if (requestedStatus == EmployeeAttendanceStatusType.Present)
			{
				throw new BusinessException(
					HRErrorCodes.AttendancePolicyEvaluationInvalidPunches,
					"Present attendance requires both Time In and Time Out.");
			}

			return new AttendanceWorkedTimeEvaluation(requestedStatus, []);
		}

		if (
			requestedStatus == EmployeeAttendanceStatusType.FullDayLeave &&
			hasTimeIn &&
			hasTimeOut &&
			!schoolLocalDeparture.HasValue &&
			timeIn!.Value.TimeOfDay == TimeSpan.Zero &&
			timeOut!.Value.TimeOfDay == TimeSpan.Zero)
		{
			return new AttendanceWorkedTimeEvaluation(requestedStatus, []);
		}

		var policies = locked?.Policies ?? await services.LazyGetRequiredService<HrPolicyResolver>().ResolveAsync(
			employee.Id,
			attendanceDate.ToDateTime(TimeOnly.MinValue),
			cancellationToken: cancellationToken);
		var policy = policies.AttendancePolicy;

		if (hasTimeIn != hasTimeOut)
		{
			return EvaluateMissingPunch(policy);
		}

		// Canonical instants measure work. School clocks determine lateness and early departure.
		var elapsed = canonicalElapsed ?? (timeOut!.Value - timeIn!.Value);
		if (elapsed <= TimeSpan.Zero)
		{
			throw new BusinessException(
				HRErrorCodes.AttendancePolicyEvaluationInvalidPunches,
				"Time Out must be after Time In.");
		}

		var shift = locked is { } day
			? day.Shifts.GetValueOrDefault(employee.Id)
				?? throw new BusinessException(HRErrorCodes.ShiftAssignmentMissing, "No employee work shift is assigned for this date.")
			: EmployeeShiftResolver.Snapshot(await services.LazyGetRequiredService<EmployeeShiftResolver>()
				.RequireAsync(employee.Id, attendanceDate));

		var shiftMinutes = (shift.EndTime.ToTimeSpan() - shift.StartTime.ToTimeSpan()).TotalMinutes;
		if (shiftMinutes <= 0)
		{
			throw new BusinessException(
				HRErrorCodes.AttendancePolicyEvaluationInvalidShift,
				"Staff shift start and end time must define a positive duration.");
		}

		if (policy.AbsentThresholdPercentage > policy.HalfDayThresholdPercentage ||
			policy.HalfDayThresholdPercentage >= policy.FullDayThresholdPercentage)
		{
			throw new BusinessException(
				HRErrorCodes.AttendancePolicyEvaluationInvalidPolicy,
				"Attendance policy thresholds are invalid. Please review full-day, half-day, and absent thresholds.");
		}

		var workedMinutes = elapsed.TotalMinutes;
		var workedPercentage = workedMinutes / shiftMinutes * 100d;
		var evaluatedStatus = StatusForPercentage(policy, workedPercentage);

		var warnings = new List<string>();
		if (evaluatedStatus != requestedStatus)
		{
			warnings.Add(AttendancePolicyWorkedTimeWarningBuilder.BuildWorkedTimeWarning(
				evaluatedStatus,
				workedMinutes,
				shiftMinutes,
				workedPercentage,
				policy.FullDayThresholdPercentage));
		}

		evaluatedStatus = await lateArrivalEvaluator.EvaluateAsync(
			employee.Id,
			attendanceDate,
			policy,
			shift,
			timeIn!.Value,
			evaluatedStatus,
			warnings,
			currentMonthPunchContext,
			cancellationToken,
			schoolLocalArrival, history: locked?.History);

		AttendancePolicyWorkedTimeWarningBuilder.AddEarlyExitWarning(policy, shift, schoolLocalDeparture?.ToTimeSpan() ?? timeOut!.Value.TimeOfDay, warnings);
		return new AttendanceWorkedTimeEvaluation(evaluatedStatus, warnings);
	}

	internal static EmployeeAttendanceStatusType StatusForPercentage(AttendancePolicy policy, double percentage) =>
		percentage >= policy.FullDayThresholdPercentage ? EmployeeAttendanceStatusType.Present
			: percentage >= policy.AbsentThresholdPercentage ? EmployeeAttendanceStatusType.HalfDayLeave
			: EmployeeAttendanceStatusType.FullDayLeave;

	internal static AttendanceWorkedTimeEvaluation EvaluateMissingPunch(AttendancePolicy policy)
	{
		return policy.MissingPunchBehavior switch
		{
			AttendanceMissingPunchBehavior.MarkAbsent => new AttendanceWorkedTimeEvaluation(
				EmployeeAttendanceStatusType.FullDayLeave,
				["Auto-marked Absent: missing punch policy applied because only one punch was provided."]),
			AttendanceMissingPunchBehavior.MarkHalfDay => new AttendanceWorkedTimeEvaluation(
				EmployeeAttendanceStatusType.HalfDayLeave,
				["Auto-marked Half Day: missing punch policy applied because only one punch was provided."]),
			_ => throw new BusinessException(
				HRErrorCodes.AttendancePolicyEvaluationInvalidPunches,
				"Time In and Time Out must both be provided before attendance policy can evaluate worked time.")
		};
	}
}
