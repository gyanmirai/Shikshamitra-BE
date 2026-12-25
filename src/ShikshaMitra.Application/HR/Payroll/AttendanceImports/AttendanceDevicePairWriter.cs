using System;
using System.Collections.Generic;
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

internal sealed record AttendanceDeviceDay(
	TakeAttendanceEntryWriter.LockedAttendanceDay Day,
	IReadOnlyDictionary<Guid, HrResolvedPolicies> Policies);

public class AttendanceDevicePairWriter(
	IEmployeeAttendanceRepository attendance,
	WorkCalendarHolidayResolver holidays,
	StaffHolidayReader staffHolidays,
	TakeAttendanceEntryWriter entries,
	IEmployeeShiftWriteFence shiftFence,
	AttendanceIntegrationRunWorkflow integration) : ITransientDependency
{
	internal async Task<Guid> PostAsync(IReadOnlyList<(AttendanceDeviceEvent First, AttendanceDeviceEvent Second)> pairs)
	{
		var source = pairs[0].First;
		var date = source.AttendanceDate;
		var staff = pairs.Select(x => x.First.EmployeeId).ToList();
		var request = new AttendanceIntegrationRunRequestDto
		{
			FileName = "device-events.json",
			ExternalCorrelationId = $"device-{Guid.NewGuid():N}",
			IntegrationProvider = source.IntegrationProvider
		};

		await shiftFence.LockManyAsync(staff);
		if (await attendance.AnyAsync(x => x.TenantId == source.TenantId &&
			staff.Contains(x.EmployeeId) && x.AttendanceDate == date))
			throw new BusinessException(HRErrorCodes.AttendanceDeviceExistingMark);

		using var day = await entries.LoadLockedDayAsync(staff, date);
		var setting = await day.Zone.Value;
		var zone = setting.Zone ?? throw new BusinessException(HRErrorCodes.AttendanceTimeZoneUnavailable);
		var policies = new Dictionary<Guid, HrResolvedPolicies>();
		var daysOff = new Dictionary<Guid, bool>();
		foreach (var (first, second) in pairs)
		{
			var (arrival, departure) = first.Direction == "in" ? (first, second) : (second, first);
			if (arrival.Direction != "in" || departure.Direction != "out" || arrival.OccurredAt >= departure.OccurredAt ||
				arrival.IntegrationProvider != departure.IntegrationProvider || arrival.IntegrationProvider != source.IntegrationProvider)
				throw new BusinessException(HRErrorCodes.AttendanceDeviceAmbiguousPair);
			if (zone.Id != arrival.SchoolTimeZone || zone.Id != departure.SchoolTimeZone)
				throw new BusinessException(HRErrorCodes.AttendanceTimeZoneSettingChanged);

			var employee = arrival.EmployeeId;
			var resolved = await day.Policies(employee);
			policies.Add(employee, resolved);
			if (resolved.AttendancePolicy.CaptureMode != AttendanceCaptureMode.Integrated)
				throw new BusinessException(HRErrorCodes.AttendanceDevicePolicyRequired);
			var calendar = resolved.AttendanceWorkCalendarPolicy;
			if (!daysOff.TryGetValue(calendar.Id, out var dayOff))
				daysOff.Add(calendar.Id, dayOff =
					PayrollMonthCalendar.IsWeeklyOff(date.DayOfWeek, calendar.WeeklyOffPattern, calendar.GetCustomWeeklyOffs()) ||
					await holidays.IsHolidayAsync(calendar, date));
			if (dayOff && !await staffHolidays.IsPayrollWorkingDayAsync(employee, date))
				throw new BusinessException(HRErrorCodes.AttendanceDeviceNotScheduled);
			if (!day.Shifts.ContainsKey(employee))
				throw new BusinessException(HRErrorCodes.ShiftAssignmentMissing);

			request.Rows.Add(new()
			{
				EmployeeId = employee, AttendanceDate = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
				Status = EmployeeAttendanceStatusType.Present,
				TimeIn = TimeZoneInfo.ConvertTime(arrival.OccurredAt, zone).ToString("O", CultureInfo.InvariantCulture),
				TimeOut = TimeZoneInfo.ConvertTime(departure.OccurredAt, zone).ToString("O", CultureInfo.InvariantCulture)
			});
		}

		var receipt = await integration.RecordAsync(request, new AttendanceDeviceDay(day, policies));
		if (receipt.CreatedCount != pairs.Count || receipt.ReplacedCount != 0)
			throw new BusinessException(HRErrorCodes.AttendanceDeviceExistingMark);
		return receipt.BatchId;
	}
}
