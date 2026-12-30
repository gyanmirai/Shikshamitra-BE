using System;
using System.Collections.Generic;
using System.Linq;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.Calendar.Holidays;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Employees.Payroll;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.HR.Payroll.Services;
using ShikshaMitra.HR.Payroll.Settings;
using ShikshaMitra.HR.Payroll.Statutory;
using ShikshaMitra.HR.Payroll.Templates;
using Shouldly;
using Xunit;

namespace ShikshaMitra.HR.Payroll;

public class PayrollChainFunctional_Tests
{
	[Theory]
	[InlineData(8, 15000, false)]
	[InlineData(9, 15000, false)]
	[InlineData(10, 15000, false)]
	[InlineData(10, 17000, true)]
	[InlineData(10, 25000, false)]
	public void Pf_rule_review_blocks_nonstandard_low_caps_without_rewriting_the_rule(int month, int ceiling, bool required)
	{
		var rule = new ProvidentFund(Guid.NewGuid(), null, "STD-PF", "Standard", 12m, 12m, PfContributionBasis.Basic, ceiling);
		rule.RequiresCeilingReview(2026, month).ShouldBe(required);
		rule.WageCeiling.ShouldBe((decimal)ceiling);
		RunPayroll.PayrollLockPreconditionGuard.IsBlockingLockIssue(RunPayroll.IssueCodes.PfRuleReviewRequired).ShouldBeTrue();
		RunPayroll.PayrollLockPreconditionGuard.IsBlockingLockIssue(RunPayroll.IssueCodes.PayrollDayCoverageRequired).ShouldBeTrue();
	}

	[Fact]
	public void Component_Month_Scope_Should_Include_Temp_Rows_Only_For_Applicable_Month()
	{
		var employeeId = Guid.NewGuid();
		var components = new List<EmployeePayrollComponent>
		{
			BuildComponent(employeeId, "Basic", 30000m, isEarning: true, semanticType: PayrollComponentSemanticType.Basic),
			BuildComponent(employeeId, "January Bonus", 100m, isEarning: true, isTemp: true, applicableMonth: new DateTime(2026, 1, 20)),
			BuildComponent(employeeId, "February Recovery", 50m, isEarning: false, isTemp: true, applicableMonth: new DateTime(2026, 2, 1)),
			BuildComponent(employeeId, "Undated Temp", 25m, isEarning: true, isTemp: true)
		};

		var januaryComponents = PayrollComponentMonthScope.FilterForMonth(components, 2026, 1);
		var februaryComponents = PayrollComponentMonthScope.FilterForMonth(components, 2026, 2);

		januaryComponents.Select(x => x.Name).ShouldBe(["Basic", "January Bonus"]);
		februaryComponents.Select(x => x.Name).ShouldBe(["Basic", "February Recovery"]);
	}

	[Fact]
	public void Full_Present_Attendance_Should_Pay_Full_Salary()
	{
		var result = PayrollComputation.Calculate(
			presentDays: 22,
			halfWorkingDays: 0,
			payableDays: 22m,
			basisDays: 22m,
			components: BuildSalaryComponents());

		result.PayableDays.ShouldBe(22m);
		result.ProrationFactor.ShouldBe(1m);
		result.BasicSalary.ShouldBe(30000m);
		result.FullGrossSalary.ShouldBe(51500m);
		result.GrossSalary.ShouldBe(51500m);
		result.TotalEarnings.ShouldBe(52000m);
		result.TotalDeduction.ShouldBe(2600m);
		result.NetPay.ShouldBe(49400m);
	}

	[Fact]
	public void Half_Days_Should_Reduce_Payable_Days_And_Prorate_Non_Temp_Lines()
	{
		var result = PayrollComputation.Calculate(
			presentDays: 20,
			halfWorkingDays: 2,
			payableDays: 21m,
			basisDays: 22m,
			components: BuildSalaryComponents());

		result.PayableDays.ShouldBe(21m);
		result.ProrationFactor.ShouldBe(21m / 22m);
		result.BasicSalary.ShouldBe(28636.36m);
		result.GrossSalary.ShouldBe(49159.09m);
		result.TotalEarnings.ShouldBe(49659.09m);
		result.TotalDeduction.ShouldBe(2509.09m);
		result.NetPay.ShouldBe(47150.00m);
		result.Earnings.ShouldContain(x => x.Source.Name == "One Time Bonus" && x.Amount == 500m);
	}

	[Fact]
	public void Pf_Should_Block_When_Custom_Earning_Has_No_Basic_Classification()
	{
		var employeeId = Guid.NewGuid();
		var pfRule = new ProvidentFund(
			Guid.NewGuid(),
			tenantId: null,
			"PF_TEST",
			"PF test rule",
			employeePercentage: 12m,
			employerPercentage: 12m,
			PfContributionBasis.Basic,
			wageCeiling: 15000m);
		var components = new List<EmployeePayrollComponent>
		{
			BuildComponent(employeeId, "Consolidated Pay", 30000m, isEarning: true),
			BuildComponent(
				employeeId,
				"Provident Fund - PF test rule",
				1800m,
				isEarning: false,
				semanticType: PayrollComponentSemanticType.EmployeeProvidentFund)
		};

		var result = PayrollComputation.Calculate(
			presentDays: 30,
			halfWorkingDays: 0,
			payableDays: 30m,
			basisDays: 30m,
			components,
			new PayrollStatutoryRuleSet(pfRule, [], IsEmploymentCessationMonth: false));

		result.Deductions.ShouldBeEmpty();
		result.EmployerContributions.ShouldBeEmpty();
		result.StatutoryIssueCodes.ShouldContain(RunPayroll.IssueCodes.PfWageBasisRequired);
		result.ProvidentFundRuleId.ShouldBe(pfRule.Id);
	}

	[Fact]
	public void External_Pf_skips_effective_rule_and_registration_warnings()
	{
		var employeeId = Guid.NewGuid();
		var pfRule = new ProvidentFund(Guid.NewGuid(), null, "PF_TEST", "PF test rule", 12m, 12m, PfContributionBasis.Basic, 15000m);
		var components = new[]
		{
			BuildComponent(employeeId, "Basic", 18000m, isEarning: true, semanticType: PayrollComponentSemanticType.Basic),
			BuildComponent(employeeId, "PF", 1800m, isEarning: false, semanticType: PayrollComponentSemanticType.EmployeeProvidentFund)
		};
		var rules = new PayrollStatutoryRuleSet(pfRule, []) { StatutoryProfile = new() { ApplyPf = true } };
		var inPlatform = PayrollComputation.Calculate(30, 0, 30m, 30m, components, rules);
		inPlatform.TotalDeduction.ShouldBe(1800m);
		inPlatform.EmployerContributionTotal.ShouldBe(1800m);
		var external = PayrollComputation.Calculate(30, 0, 30m, 30m, components, rules with { PfHandledExternally = true });
		external.TotalDeduction.ShouldBe(0m);
		external.EmployerContributionTotal.ShouldBe(0m);
		external.ProvidentFundRuleId.ShouldBeNull();
		external.StatutoryApplication!.Profile.ApplyPf.ShouldBeTrue();
		external.StatutoryApplication.ProvidentFund.Apply.ShouldBeFalse();
		external.StatutoryApplication.ProvidentFund.Reason.ShouldBe(PayrollSchemeApplication.PfExternalReason);
		external.StatutoryIssueCodes.ShouldNotContain(code => code.StartsWith("PF_", StringComparison.Ordinal));
	}

	[Fact]
	public void Approved_Paid_Leave_Should_Restore_Payable_Units_For_Working_Day_Mode()
	{
		var basis = BuildWorkingDaysBasis(2026, 4);
		var attendance = new List<PayrollApprovedAttendanceDay>
		{
			new(new DateOnly(2026, 4, 1), EmployeeAttendanceStatusType.Present, 1m),
			new(new DateOnly(2026, 4, 2), EmployeeAttendanceStatusType.FullDayLeave, 0m)
		};
		var leaveUnits = new Dictionary<DateOnly, PayrollLeaveUnits>
		{
			[new DateOnly(2026, 4, 2)] = new(PaidUnits: 1m, UnpaidUnits: 0m)
		};

		var result = PayrollAttendanceCalculator.CalculatePayableDays(
			attendance,
			basis,
			2026,
			4,
			holidays: [],
			leaveUnits);

		result.PresentDays.ShouldBe(1);
		result.PayableDays.ShouldBe(2m);
	}

	[Fact]
	public void Approved_Lop_Should_Not_Restore_Payable_Units()
	{
		var basis = BuildWorkingDaysBasis(2026, 4);
		var attendance = new List<PayrollApprovedAttendanceDay>
		{
			new(new DateOnly(2026, 4, 1), EmployeeAttendanceStatusType.Present, 1m),
			new(new DateOnly(2026, 4, 2), EmployeeAttendanceStatusType.FullDayLeave, 0m)
		};
		var leaveUnits = new Dictionary<DateOnly, PayrollLeaveUnits>
		{
			[new DateOnly(2026, 4, 2)] = new(PaidUnits: 0m, UnpaidUnits: 1m)
		};

		var result = PayrollAttendanceCalculator.CalculatePayableDays(
			attendance,
			basis,
			2026,
			4,
			holidays: [],
			leaveUnits);

		result.PresentDays.ShouldBe(1);
		result.PayableDays.ShouldBe(1m);
	}

	[Fact]
	public void Approved_Unpaid_Leave_Should_Remove_Payable_Units_From_Existing_Attendance()
	{
		var basis = BuildWorkingDaysBasis(2026, 4);
		var attendance = new List<EmployeeAttendance>
		{
			BuildAttendance(new DateOnly(2026, 4, 1), EmployeeAttendanceStatusType.Present),
			BuildAttendance(new DateOnly(2026, 4, 2), EmployeeAttendanceStatusType.Present)
		};
		var leaveUnits = new Dictionary<DateOnly, PayrollLeaveUnits>
		{
			[new DateOnly(2026, 4, 2)] = new(PaidUnits: 0m, UnpaidUnits: 1m)
		};

		var result = PayrollAttendanceCalculator.CalculatePayableDays(
			attendance,
			basis,
			2026,
			4,
			holidays: [],
			leaveUnits);

		result.PresentDays.ShouldBe(2);
		result.PayableDays.ShouldBe(1m);
	}

	[Fact]
	public void Approved_Half_Day_Unpaid_Leave_Should_Cap_Full_Attendance_To_Half_Payable_Day()
	{
		var basis = BuildWorkingDaysBasis(2026, 4);
		var attendance = new List<EmployeeAttendance>
		{
			BuildAttendance(new DateOnly(2026, 4, 1), EmployeeAttendanceStatusType.Present)
		};
		var leaveUnits = new Dictionary<DateOnly, PayrollLeaveUnits>
		{
			[new DateOnly(2026, 4, 1)] = new(PaidUnits: 0m, UnpaidUnits: 0.5m)
		};

		var result = PayrollAttendanceCalculator.CalculatePayableDays(
			attendance,
			basis,
			2026,
			4,
			holidays: [],
			leaveUnits);

		result.PresentDays.ShouldBe(1);
		result.PayableDays.ShouldBe(0.5m);
	}

	[Theory]
	[InlineData(DayCalculationType.WorkingDays, 22)]
	[InlineData(DayCalculationType.TotalMonthDays, 30)]
	[InlineData(DayCalculationType.ManualDays, 26)]
	public void Denominator_Mode_Should_Control_Proration_Basis(DayCalculationType mode, decimal expectedBasisDays)
	{
		var basis = new PayrollBasisDaysResult(
			expectedBasisDays,
			mode,
			UsedTenantDefault: false,
			SaturdayWorkPolicy.FullDay,
			BuildWeekdayUnits(2026, 4));

		var factor = PayrollProrationCalculator.CalculateProrationFactor(basis.BasisDays, payableDays: 20m);

		factor.ShouldBe(Math.Min(1m, 20m / expectedBasisDays));
		PayrollDayCalculationApiLabels.ToApiString(mode).ShouldNotBeNullOrWhiteSpace();
	}

	[Theory]
	[InlineData(DayCalculationType.TotalMonthDays, 31)]
	[InlineData(DayCalculationType.ManualDays, 30)]
	public void Full_working_month_receives_full_salary_basis(DayCalculationType mode, int days)
	{
		var units = BuildWeekdayUnits(2026, 10);
		var basis = new PayrollBasisDaysResult(days, mode, false, SaturdayWorkPolicy.FullDay, units);
		var records = units.Where(x => x.Value > 0).Select(x => BuildAttendance(x.Key, EmployeeAttendanceStatusType.Present)).ToList();
		var result = PayrollAttendanceCalculator.CalculatePayableDays(records, basis, 2026, 10, []);
		result.PayableDays.ShouldBe((decimal)days);
		result.MissingDates.ShouldBeEmpty();
		var fullyUnpaid = units.Where(day => day.Value > 0m)
			.ToDictionary(day => day.Key, day => new PayrollLeaveUnits(0m, day.Value));
		PayrollAttendanceCalculator.CalculatePayableDays(Array.Empty<EmployeeAttendance>(), basis, 2026, 10, [], fullyUnpaid)
			.PayableDays.ShouldBe(0m);
		var absentMonth = records.Select(x => BuildAttendance(x.AttendanceDate, EmployeeAttendanceStatusType.FullDayLeave)).ToList();
		var absentSummary = PayrollAttendanceCalculator.CalculatePayableDays(absentMonth, basis, 2026, 10, []);
		absentSummary.PayableDays.ShouldBe(0m);
		absentSummary.MissingDates.ShouldBeEmpty();
		var partialBasis = basis with { EmploymentEndDate = new DateOnly(2026, 10, 25) };
		var partialMonth = PayrollAttendanceCalculator.CalculatePayableDays(records, partialBasis, 2026, 10, [],
			employmentStartDate: new DateOnly(2026, 10, 16));
		partialMonth.PayableDays.ShouldBe(days * 10m / 31m);
		partialMonth.MissingDates.ShouldBeEmpty();
		var shortDay = records[1].AttendanceDate;
		units[shortDay] = 0.5m;
		var unpaidShortDay = new Dictionary<DateOnly, PayrollLeaveUnits> { [shortDay] = new(0m, 0.5m) };
		PayrollAttendanceCalculator.CalculatePayableDays(records, basis, 2026, 10, [], unpaidShortDay)
			.PayableDays.ShouldBe(days - 0.5m);
		var approvedDays = records.Select(x => new PayrollApprovedAttendanceDay(x.AttendanceDate, x.StatusType, 1m)).ToList();
		PayrollAttendanceCalculator.CalculatePayableDays(approvedDays, basis, 2026, 10, [], unpaidShortDay)
			.PayableDays.ShouldBe(days - 0.5m);
		var missed = records[0].AttendanceDate;
		records.RemoveAt(0);
		PayrollAttendanceCalculator.CalculatePayableDays(records, basis, 2026, 10, []).MissingDates.ShouldBe([missed]);
		var leave = new Dictionary<DateOnly, PayrollLeaveUnits> { [missed] = new(0m, 1m) };
		var unpaid = PayrollAttendanceCalculator.CalculatePayableDays(records, basis, 2026, 10, [], leave);
		unpaid.PayableDays.ShouldBe(days - 1m);
		unpaid.MissingDates.ShouldBeEmpty();
		records.Add(BuildAttendance(missed, EmployeeAttendanceStatusType.FullDayLeave));
		var absent = PayrollAttendanceCalculator.CalculatePayableDays(records, basis, 2026, 10, []);
		absent.PayableDays.ShouldBe(days - 1m);
		absent.MissingDates.ShouldBeEmpty();
	}

	[Fact]
	public void Total_Month_Days_Should_Not_Pay_Missing_Attendance_By_Default()
	{
		var basis = new PayrollBasisDaysResult(
			BasisDays: 30m,
			EffectiveMode: DayCalculationType.TotalMonthDays,
			UsedTenantDefault: false,
			SaturdayWorkPolicy.FullDay,
			BuildWeekdayUnits(2026, 4));

		var result = PayrollAttendanceCalculator.CalculatePayableDays(
			Array.Empty<EmployeeAttendance>(),
			basis,
			2026,
			4,
			holidays: []);

		result.PresentDays.ShouldBe(0);
		result.PayableDays.ShouldBe(0m);
	}

	[Fact]
	public void Total_Month_Days_Should_Use_Final_Attendance_Status()
	{
		var basis = new PayrollBasisDaysResult(
			BasisDays: 30m,
			EffectiveMode: DayCalculationType.TotalMonthDays,
			UsedTenantDefault: false,
			SaturdayWorkPolicy.FullDay,
			BuildWeekdayUnits(2026, 4));
		var attendance = new List<EmployeeAttendance>
		{
			BuildAttendance(new DateOnly(2026, 4, 1), EmployeeAttendanceStatusType.Present),
			BuildAttendance(new DateOnly(2026, 4, 2), EmployeeAttendanceStatusType.HalfDayLeave),
			BuildAttendance(new DateOnly(2026, 4, 3), EmployeeAttendanceStatusType.FullDayLeave)
		};

		var result = PayrollAttendanceCalculator.CalculatePayableDays(
			attendance,
			basis,
			2026,
			4,
			holidays: []);

		result.PresentDays.ShouldBe(1);
		result.HalfWorkingDays.ShouldBe(1);
		result.PayableDays.ShouldBe(1.5m);
	}

	[Fact]
	public void Work_Calendar_SaturdaySunday_Should_Exclude_Saturday_And_Sunday()
	{
		var calendar = BuildWorkCalendar(AttendanceWeeklyOffPattern.SaturdaySunday);

		var units = PayrollMonthCalendar.BuildWorkingUnitsByDate(
			2026,
			6,
			holidays: [],
			SaturdayWorkPolicy.FullDay,
			holidayOverrides: [],
			calendar);

		units[new DateOnly(2026, 6, 6)].ShouldBe(0m);
		units[new DateOnly(2026, 6, 7)].ShouldBe(0m);
		units.Values.Sum().ShouldBe(22m);
	}

	[Theory]
	[InlineData(SaturdayWorkPolicy.FullDay, 1, 26)]
	[InlineData(SaturdayWorkPolicy.HalfDay, 0.5, 24)]
	[InlineData(SaturdayWorkPolicy.Off, 0, 22)]
	public void Work_Calendar_Sunday_Should_Allow_Saturday_And_Apply_Saturday_Policy(
		SaturdayWorkPolicy saturdayWorkPolicy,
		double expectedSaturdayUnit,
		double expectedMonthUnits)
	{
		var calendar = BuildWorkCalendar(AttendanceWeeklyOffPattern.Sunday);

		var units = PayrollMonthCalendar.BuildWorkingUnitsByDate(
			2026,
			6,
			holidays: [],
			saturdayWorkPolicy,
			holidayOverrides: [],
			calendar);

		units[new DateOnly(2026, 6, 6)].ShouldBe(Convert.ToDecimal(expectedSaturdayUnit));
		units[new DateOnly(2026, 6, 7)].ShouldBe(0m);
		units.Values.Sum().ShouldBe(Convert.ToDecimal(expectedMonthUnits));
	}

	[Fact]
	public void Work_Calendar_Custom_Should_Respect_Custom_Weekly_Offs_Before_Saturday_Policy()
	{
		var calendar = BuildWorkCalendar(AttendanceWeeklyOffPattern.Custom, new List<int> { 6 });

		var units = PayrollMonthCalendar.BuildWorkingUnitsByDate(
			2026,
			6,
			holidays: [],
			SaturdayWorkPolicy.FullDay,
			holidayOverrides: [],
			calendar);

		units[new DateOnly(2026, 6, 6)].ShouldBe(0m);
		units[new DateOnly(2026, 6, 7)].ShouldBe(1m);
		units.Values.Sum().ShouldBe(26m);
	}

	[Fact]
	public void Work_Calendar_Holiday_Should_Reduce_Working_Days_Basis()
	{
		var calendar = BuildWorkCalendar(AttendanceWeeklyOffPattern.SaturdaySunday);
		var holiday = BuildHoliday(new DateTime(2026, 6, 3));

		var units = PayrollMonthCalendar.BuildWorkingUnitsByDate(
			2026,
			6,
			[holiday],
			SaturdayWorkPolicy.FullDay,
			holidayOverrides: [],
			calendar);

		units[new DateOnly(2026, 6, 3)].ShouldBe(0m);
		units.Values.Sum().ShouldBe(21m);
	}

	[Fact]
	public void Unpaid_Payroll_Holiday_Override_Should_Reduce_Working_Days_Basis()
	{
		var calendar = BuildWorkCalendar(AttendanceWeeklyOffPattern.SaturdaySunday);
		var holiday = BuildHoliday(new DateTime(2026, 6, 3));
		var overrides = new List<PayrollHolidayOverride>
		{
			new(new DateTime(2026, 6, 3), "Unpaid Override", IncludedInPayroll: false, CalendarHolidayId: holiday.Id)
		};

		var units = PayrollMonthCalendar.BuildWorkingUnitsByDate(
			2026,
			6,
			[holiday],
			SaturdayWorkPolicy.FullDay,
			overrides,
			calendar);

		units[new DateOnly(2026, 6, 3)].ShouldBe(0m);
		units.Values.Sum().ShouldBe(21m);
	}

	[Fact]
	public void Attendance_On_Work_Calendar_Holiday_Should_Not_Contribute_Payable_Units()
	{
		var workingUnits = BuildWeekdayUnits(2026, 6);
		workingUnits[new DateOnly(2026, 6, 3)] = 0m;
		var basis = new PayrollBasisDaysResult(
			BasisDays: 21m,
			EffectiveMode: DayCalculationType.WorkingDays,
			UsedTenantDefault: false,
			SaturdayWorkPolicy.FullDay,
			workingUnits);
		var attendance = new List<EmployeeAttendance>
		{
			BuildAttendance(new DateOnly(2026, 6, 3), EmployeeAttendanceStatusType.Present)
		};

		var result = PayrollAttendanceCalculator.CalculatePayableDays(
			attendance,
			basis,
			2026,
			6,
			holidays: []);

		result.PresentDays.ShouldBe(0);
		result.PayableDays.ShouldBe(0m);
	}

	[Fact]
	public void Full_Month_Holiday_Should_Return_Zero_Basis_And_Zero_Proration()
	{
		var calendar = BuildWorkCalendar(AttendanceWeeklyOffPattern.SaturdaySunday);
		var holiday = BuildHoliday(new DateTime(2026, 6, 1), new DateTime(2026, 6, 30));
		var workingUnits = PayrollMonthCalendar.BuildWorkingUnitsByDate(
			2026,
			6,
			[holiday],
			SaturdayWorkPolicy.FullDay,
			holidayOverrides: [],
			calendar);
		var basis = new PayrollBasisDaysResult(
			BasisDays: workingUnits.Values.Sum(),
			EffectiveMode: DayCalculationType.WorkingDays,
			UsedTenantDefault: false,
			SaturdayWorkPolicy.FullDay,
			workingUnits);
		var attendance = new List<EmployeeAttendance>
		{
			BuildAttendance(new DateOnly(2026, 6, 3), EmployeeAttendanceStatusType.Present)
		};

		var result = PayrollAttendanceCalculator.CalculatePayableDays(
			attendance,
			basis,
			2026,
			6,
			holidays: []);

		basis.BasisDays.ShouldBe(0m);
		result.PresentDays.ShouldBe(0);
		result.PayableDays.ShouldBe(0m);
		PayrollProrationCalculator.CalculateProrationFactor(basis.BasisDays, result.PayableDays).ShouldBe(0m);
	}

	[Fact]
	public void Attendance_Before_Joining_Date_Should_Not_Count_For_Payroll()
	{
		var basis = new PayrollBasisDaysResult(
			BasisDays: 30m,
			EffectiveMode: DayCalculationType.TotalMonthDays,
			UsedTenantDefault: false,
			SaturdayWorkPolicy.FullDay,
			BuildWeekdayUnits(2026, 4));
		var attendance = new List<EmployeeAttendance>
		{
			BuildAttendance(new DateOnly(2026, 4, 24), EmployeeAttendanceStatusType.Present),
			BuildAttendance(new DateOnly(2026, 4, 27), EmployeeAttendanceStatusType.Present),
			BuildAttendance(new DateOnly(2026, 4, 30), EmployeeAttendanceStatusType.Present)
		};

		var result = PayrollAttendanceCalculator.CalculatePayableDays(
			attendance,
			basis,
			2026,
			4,
			holidays: [],
			leaveUnitsByDate: null,
			employmentStartDate: new DateOnly(2026, 4, 27));

		result.PresentDays.ShouldBe(2);
		result.PayableDays.ShouldBe(2m);
	}

	[Fact]
	public void Approved_Paid_Leave_Before_Joining_Date_Should_Not_Restore_Payable_Units()
	{
		var basis = BuildWorkingDaysBasis(2026, 4);
		var attendance = new List<EmployeeAttendance>();
		var leaveUnits = new Dictionary<DateOnly, PayrollLeaveUnits>
		{
			[new DateOnly(2026, 4, 24)] = new(PaidUnits: 1m, UnpaidUnits: 0m),
			[new DateOnly(2026, 4, 27)] = new(PaidUnits: 1m, UnpaidUnits: 0m)
		};

		var result = PayrollAttendanceCalculator.CalculatePayableDays(
			attendance,
			basis,
			2026,
			4,
			holidays: [],
			leaveUnits,
			employmentStartDate: new DateOnly(2026, 4, 25));

		result.PayableDays.ShouldBe(1m);
	}

	private static PayrollBasisDaysResult BuildWorkingDaysBasis(int year, int month)
	{
		var workingUnits = BuildWeekdayUnits(year, month);
		return new PayrollBasisDaysResult(
			BasisDays: 22m,
			EffectiveMode: DayCalculationType.WorkingDays,
			UsedTenantDefault: false,
			SaturdayWorkPolicy.FullDay,
			workingUnits);
	}

	private static Dictionary<DateOnly, decimal> BuildWeekdayUnits(int year, int month)
	{
		var units = new Dictionary<DateOnly, decimal>();
		for (var day = 1; day <= DateTime.DaysInMonth(year, month); day++)
		{
			var date = new DateOnly(year, month, day);
			var dayOfWeek = date.DayOfWeek;
			units[date] = dayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday ? 0m : 1m;
		}

		return units;
	}

	private static WorkCalendarPolicy BuildWorkCalendar(
		AttendanceWeeklyOffPattern weeklyOffPattern,
		IReadOnlyList<int>? customWeeklyOffs = null) => new(
		Guid.NewGuid(),
		tenantId: null,
		Guid.NewGuid(),
		"Payroll Calendar",
		HrPolicyStatus.Active,
		new DateTime(2026, 4, 1),
		new DateTime(2027, 3, 31),
		weeklyOffPattern,
		customWeeklyOffs,
		WorkCalendarHolidaySyncMode.Snapshot);

	private static Holiday BuildHoliday(DateTime date, DateTime? toDate = null) =>
		Holiday.Create(
			tenantId: null,
			Guid.NewGuid(),
			"Payroll Holiday",
			Guid.NewGuid(),
			DateOnly.FromDateTime(date.Date),
			DateOnly.FromDateTime((toDate ?? date).Date));

	private static List<EmployeePayrollComponent> BuildSalaryComponents()
	{
		var employeeId = Guid.NewGuid();
		return new List<EmployeePayrollComponent>
		{
			BuildComponent(employeeId, "Basic", 30000m, isEarning: true, semanticType: PayrollComponentSemanticType.Basic),
			BuildComponent(employeeId, "HRA", 12000m, isEarning: true),
			BuildComponent(employeeId, "Special Allowance", 9500m, isEarning: true),
			BuildComponent(employeeId, "One Time Bonus", 500m, isEarning: true, isTemp: true),
			BuildComponent(employeeId, "PF", 1800m, isEarning: false),
			BuildComponent(employeeId, "Professional Tax", 200m, isEarning: false),
			BuildComponent(employeeId, "One Time Recovery", 600m, isEarning: false, isTemp: true)
		};
	}

	private static EmployeePayrollComponent BuildComponent(
		Guid employeeId,
		string name,
		decimal amount,
		bool isEarning,
		bool isTemp = false,
		DateTime? applicableMonth = null,
		PayrollComponentSemanticType semanticType = PayrollComponentSemanticType.Ordinary) => new(
		Guid.NewGuid(),
		employeeId,
		name,
		componentId: null,
		description: null,
		amount,
		isFixed: true,
		isTemp,
		applicableMonth,
		SalaryComponentType.Fixed,
		SalaryComponentDependency.None,
		isEarning,
		usesMasterValue: true,
		semanticType);

	private static EmployeeAttendance BuildAttendance(
		DateOnly date,
		EmployeeAttendanceStatusType status) => new()
	{
		EmployeeId = Guid.NewGuid(),
		AttendanceDate = date,
		StatusType = status
	};
}
