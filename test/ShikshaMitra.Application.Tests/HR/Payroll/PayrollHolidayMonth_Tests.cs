using System;
using System.Collections.Generic;
using System.Linq;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.Payroll.Services;
using ShikshaMitra.HR.Payroll.Settings;
using ShikshaMitra.HR.Policies;
using Shouldly;
using Xunit;

namespace ShikshaMitra.HR.Payroll;

public class PayrollHolidayMonth_Tests
{
	[Theory]
	[InlineData(1, 31, 31)]
	[InlineData(17, 31, 15)]
	[InlineData(1, 10, 10)]
	public void A_month_without_working_days_pays_the_monthly_salary_for_the_days_employed(int first, int last, int payable)
	{
		var units = Units(_ => 0m);
		var basis = Resolve(DayCalculationType.WorkingDays, units) with { EmploymentEndDate = new DateOnly(2026, 5, last) };

		basis.EffectiveMode.ShouldBe(DayCalculationType.TotalMonthDays);
		basis.BasisDays.ShouldBe(31m);
		var days = PayrollAttendanceCalculator.CalculatePayableDays(new List<ShikshaMitra.HR.Employees.EmployeeAttendance>(),
			basis, 2026, 5, [], null, new DateOnly(2026, 5, first));
		days.PayableDays.ShouldBe(payable);
		days.MissingDates.ShouldBeEmpty();
	}

	[Fact]
	public void One_working_day_keeps_the_working_day_basis_and_still_needs_its_mark()
	{
		var units = Units(day => day == new DateOnly(2026, 5, 4) ? 1m : 0m);
		var basis = Resolve(DayCalculationType.WorkingDays, units);

		basis.EffectiveMode.ShouldBe(DayCalculationType.WorkingDays);
		basis.BasisDays.ShouldBe(1m);
		PayrollAttendanceCalculator.CalculatePayableDays(new List<ShikshaMitra.HR.Employees.EmployeeAttendance>(),
			basis, 2026, 5, []).MissingDates.ShouldBe([new DateOnly(2026, 5, 4)]);
	}

	private static Dictionary<DateOnly, decimal> Units(Func<DateOnly, decimal> unit) =>
		Enumerable.Range(1, 31).Select(day => new DateOnly(2026, 5, day)).ToDictionary(day => day, unit);

	private static PayrollBasisDaysResult Resolve(DayCalculationType mode, Dictionary<DateOnly, decimal> units) =>
		PayrollBasisDays.ResolvePolicy(new PayrollPolicy(Guid.NewGuid(), null, Guid.NewGuid(), Guid.NewGuid(), "Payroll",
			HrPolicyStatus.Active, true, mode, null, [], SaturdayWorkPolicy.FullDay, []), 2026, 5, units.Values.Sum(), units);
}
