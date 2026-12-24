using ShikshaMitra.HR.WorkShifts;
using System;
using System.Collections.Generic;
using System.Linq;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Employees.Payroll;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.Services;
using ShikshaMitra.HR.Payroll.Settings;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.TenantSettings;
using Shouldly;
using Volo.Abp;
using Xunit;

namespace ShikshaMitra.HR.Payroll;

public class PayrollRunItemPreview_Tests
{
	[Fact]
	public void Overtime_Should_Use_Attendance_Clock_Time_Independently_Of_The_Server_Timezone()
	{
		var attendance = CreateAttendance(
			new DateTimeOffset(2027, 3, 1, 7, 0, 0, TimeSpan.Zero),
			new DateTimeOffset(2027, 3, 1, 19, 0, 0, TimeSpan.Zero));

		AssertNinetyMinuteOvertime(attendance);
	}

	[Fact]
	public void Overtime_Should_Use_The_Canonical_Clock_When_Ef_Projects_A_Local_Server_Offset()
	{
		var serverOffset = TimeSpan.FromHours(-8);
		var attendance = CreateAttendance(
			new DateTimeOffset(2027, 2, 28, 23, 0, 0, serverOffset),
			new DateTimeOffset(2027, 3, 1, 11, 0, 0, serverOffset));

		AssertNinetyMinuteOvertime(attendance);
	}

	[Theory]
	[InlineData(330)]
	[InlineData(-480)]
	public void Overtime_uses_the_accepted_school_departure_even_across_UTC_midnight(int offsetMinutes)
	{
		var offset = TimeSpan.FromMinutes(offsetMinutes);
		var attendance = CreateAttendance(
			new DateTimeOffset(2027, 3, 1, 7, 0, 0, offset).ToUniversalTime(),
			new DateTimeOffset(2027, 3, 1, 19, 0, 0, offset).ToUniversalTime());
		attendance.SchoolLocalTimeIn = new(7, 0);
		attendance.SchoolLocalTimeOut = new(19, 0);
		attendance.ResolvedPunchInUtc = attendance.TimeIn;
		attendance.ResolvedPunchOutUtc = attendance.TimeOut;
		AssertNinetyMinuteOvertime(attendance);
	}

	private static EmployeeAttendance CreateAttendance(DateTimeOffset timeIn, DateTimeOffset timeOut)
	{
		return new EmployeeAttendance
		{
			EmployeeId = Guid.NewGuid(),
			AttendanceDate = new DateOnly(2027, 3, 1),
			StatusType = EmployeeAttendanceStatusType.Present,
			TimeIn = timeIn,
			TimeOut = timeOut
		};
	}

	[Theory]
	[InlineData(AttendanceOvertimeRate.OnePointFiveX)]
	[InlineData(AttendanceOvertimeRate.TwoX)]
	public void Overtime_can_be_replayed_from_the_frozen_policy_without_a_live_policy(AttendanceOvertimeRate rate)
	{
		var attendance = CreateAttendance(
			new DateTimeOffset(2027, 3, 1, 7, 0, 0, TimeSpan.Zero),
			new DateTimeOffset(2027, 3, 1, 19, 0, 0, TimeSpan.Zero));
		AssertNinetyMinuteOvertime(attendance, replay: true, rate);
	}

	[Fact]
	public void Payroll_rejects_unsupported_rate_instead_of_omitting_overtime_pay()
	{
		var attendance = CreateAttendance(
			new DateTimeOffset(2027, 3, 1, 7, 0, 0, TimeSpan.Zero),
			new DateTimeOffset(2027, 3, 1, 19, 0, 0, TimeSpan.Zero));
		Should.Throw<BusinessException>(() => AssertNinetyMinuteOvertime(attendance, rate: (AttendanceOvertimeRate)2))
			.Code.ShouldBe(HRErrorCodes.UnsupportedAttendanceOvertimeRate);
	}

	[Fact]
	public void Attendance_policy_rejects_flat_overtime_at_the_request_boundary()
	{
		var input = new CreateUpdateAttendancePolicyDto { OvertimeEnabled = true, OvertimeRate = "flat", MinOvertimeMinutes = 30 };
		new CreateUpdateAttendancePolicyDtoValidator().Validate(input).Errors
			.ShouldContain(error => error.PropertyName == nameof(input.OvertimeRate));
		Should.Throw<BusinessException>(() => HrPolicyMapping.ParseOvertimeRate(input.OvertimeRate))
			.Code.ShouldBe(HRErrorCodes.UnsupportedAttendanceOvertimeRate);
	}

	private static void AssertNinetyMinuteOvertime(EmployeeAttendance attendance, bool replay = false,
		AttendanceOvertimeRate rate = AttendanceOvertimeRate.TwoX)
	{
		var component = new EmployeePayrollComponent(
			Guid.NewGuid(),
			attendance.EmployeeId,
			"Basic Pay",
			componentId: null,
			description: null,
			amount: 30_000m,
			isFixed: true,
			isTemp: false,
			applicableMonth: new DateTime(2027, 3, 1),
			SalaryComponentType.Fixed,
			SalaryComponentDependency.None,
			isEarning: true,
			usesMasterValue: false);
		var shift = new ShiftManagement
		{
			ShiftName = "Overtime shift",
			StartTime = new TimeOnly(7, 0),
			EndTime = new TimeOnly(17, 30)
		};
		var policy = new AttendancePolicy(
			Guid.NewGuid(),
			tenantId: Guid.NewGuid(),
			academicYearId: Guid.NewGuid(),
			workCalendarPolicyId: Guid.NewGuid(),
			"Overtime policy",
			HrPolicyStatus.Active,
			isDefault: false,
			AttendanceCaptureMode.ManualWithTime,
			fullDayThresholdPercentage: 75,
			halfDayThresholdPercentage: 50,
			absentThresholdPercentage: 0,
			AttendanceMissingPunchBehavior.RequiresReview,
			manualCorrectionAllowed: true,
			graceTime: 0,
			maxLateAllowedPerMonth: 0,
			AttendancePenaltyType.None,
			penaltyCountThreshold: 0,
			earlyExitEnabled: false,
			earlyExitGraceTime: 0,
			overtimeEnabled: true,
			rate,
			minOvertimeMinutes: 30,
			AttendanceHolidayWorkBehavior.Paid,
			payrollPreviewEnabled: true);

		var preview = PayrollRunItemPreview.Prepare(
			[attendance],
			[component],
			[],
			new PayrollBasisDaysResult(27m, DayCalculationType.WorkingDays, false),
			2027,
			3,
			[],
			leaveUnitsByDate: null,
			previousMonthNetPay: null,
			employmentStartDate: null,
			new EmployeeWorkSchedule([new EmployeeShiftAssignment(Guid.NewGuid(), attendance.EmployeeId, new EmployeeWorkShift(shift.Id, shift.TenantId, shift.ShiftName ?? "Shift", shift.StartTime, shift.EndTime), new DateOnly(2027, 3, 1))]),
			replay ? null : policy,
			frozen: replay ? FrozenAttendancePolicy.From(policy) : null);

		var overtime = preview.Computation.Earnings.Single(x => x.Source.Name == "Overtime Pay");
		overtime.Source.Id.ShouldBe(policy.Id);
		overtime.Source.Description.ShouldBe("90 overtime minutes");
		overtime.Amount.ShouldBe(rate == AttendanceOvertimeRate.OnePointFiveX ? 238.10m : 317.46m);
	}
}
