using System;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.AttendanceAndLeaves.TakeAttendance;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.Services;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.HR.WorkShifts;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.HR.Payroll.AttendanceImports;

public class AttendanceDevicePairWriter(
	IEmployeeAttendanceRepository attendance,
	HrAttendanceWorkCalendarResolver calendars,
	WorkCalendarHolidayResolver holidays,
	EmployeeShiftResolver shifts,
	IEmployeeShiftWriteFence shiftFence,
	HrAttendanceTimeZoneStore zones,
	AttendanceIntegrationRunWorkflow integration) : ITransientDependency
{
	public async Task<Guid> PostAsync(AttendanceDeviceEvent first, AttendanceDeviceEvent second)
	{
		var (arrival, departure) = first.Direction == "in" ? (first, second) : (second, first);
		if (arrival.Direction != "in" || departure.Direction != "out" || arrival.OccurredAt >= departure.OccurredAt ||
			arrival.IntegrationProvider != departure.IntegrationProvider)
			throw new BusinessException(HRErrorCodes.AttendanceDeviceAmbiguousPair);

		var zone = (await zones.ReadAsync()).Zone ?? throw new BusinessException(HRErrorCodes.AttendanceTimeZoneUnavailable);
		if (zone.Id != arrival.SchoolTimeZone || zone.Id != departure.SchoolTimeZone)
			throw new BusinessException(HRErrorCodes.AttendanceTimeZoneSettingChanged);

		var employee = arrival.EmployeeId;
		var date = arrival.AttendanceDate;
		await shiftFence.LockAsync(employee);
		if (await attendance.AnyAsync(x => x.TenantId == arrival.TenantId &&
			x.EmployeeId == employee && x.AttendanceDate == date))
			throw new BusinessException(HRErrorCodes.AttendanceDeviceExistingMark);

		var (policy, calendar) = await calendars.ResolveAttendanceAsync(employee, date.ToDateTime(TimeOnly.MinValue));
		if (policy.CaptureMode != AttendanceCaptureMode.Integrated)
			throw new BusinessException(HRErrorCodes.AttendanceDevicePolicyRequired);
		if (PayrollMonthCalendar.IsWeeklyOff(date.DayOfWeek, calendar.WeeklyOffPattern, calendar.GetCustomWeeklyOffs()) ||
			(await holidays.GetAsync(calendar.AcademicYearId, calendar))
				.Any(x => x.IsIncluded && x.FromDate <= date && x.ToDate >= date))
			throw new BusinessException(HRErrorCodes.AttendanceDeviceNotScheduled);
		await shifts.RequireAsync(employee, date);

		var receipt = await integration.RecordIntegrationRunAsync(new AttendanceIntegrationRunRequestDto
		{
			FileName = "device-events.json",
			ExternalCorrelationId = $"device-{Guid.NewGuid():N}",
			IntegrationProvider = arrival.IntegrationProvider,
			Rows = [new()
			{
				EmployeeId = employee, AttendanceDate = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
				Status = EmployeeAttendanceStatusType.Present,
				TimeIn = TimeZoneInfo.ConvertTime(arrival.OccurredAt, zone).ToString("O", CultureInfo.InvariantCulture),
				TimeOut = TimeZoneInfo.ConvertTime(departure.OccurredAt, zone).ToString("O", CultureInfo.InvariantCulture)
			}]
		});
		if (receipt.CreatedCount != 1 || receipt.ReplacedCount != 0)
			throw new BusinessException(HRErrorCodes.AttendanceDeviceExistingMark);
		return receipt.BatchId;
	}
}
