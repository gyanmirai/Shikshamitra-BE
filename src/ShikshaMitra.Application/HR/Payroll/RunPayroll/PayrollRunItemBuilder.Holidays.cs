using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using ShikshaMitra.HR.Calendar.Holidays;
using ShikshaMitra.HR.Payroll.Services;
using ShikshaMitra.HR.Payroll.Settings;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

internal static partial class PayrollRunItemBuilder
{
	public static string BuildHolidayImpactJson(
		int year,
		int month,
		IReadOnlyList<Holiday> holidays,
		IReadOnlyList<PayrollHolidayOverride> holidayOverrides)
	{
		var items = PayrollMonthCalendar.GetResolvedHolidayDaysInMonth(year, month, holidays, holidayOverrides)
			.Select(x => new
			{
				date = x.Date.ToString("yyyy-MM-dd"),
				calendarHolidayId = x.CalendarHolidayId,
				holidayName = x.HolidayName,
				payrollImpact = "excluded",
				x.IsPayrollOnly
			})
			.ToList();

		return JsonSerializer.Serialize(items);
	}
}
