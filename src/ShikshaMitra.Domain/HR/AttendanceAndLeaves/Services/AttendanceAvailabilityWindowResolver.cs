using ShikshaMitra.HR.WorkShifts;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.TenantSettings;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Domain.Services;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

public class AttendanceAvailabilityWindowResolver(EmployeeShiftResolver shiftResolver)
	: DomainService
{
	public async Task<(TimeOnly Start, TimeOnly End)> ResolveAsync(
		Employee employee,
		bool isFullDay,
		TimeOnly fallbackStart,
		TimeOnly fallbackEnd, DateOnly date)
	{
		var shift = await shiftResolver.FindShiftAsync(employee.Id, date);
		return Resolve(shift, isFullDay, fallbackStart, fallbackEnd);
	}

	public Task<List<EmployeeShiftAssignment>> LoadShiftsAsync(IEnumerable<Employee> employees, DateOnly from, DateOnly to) => shiftResolver.LoadAsync(employees.Select(x => x.Id), from, to);

	public static (TimeOnly Start, TimeOnly End) Resolve(
		EmployeeWorkShift? shift,
		bool isFullDay,
		TimeOnly fallbackStart,
		TimeOnly fallbackEnd)
	{

		if (shift == null || shift.EndTime <= shift.StartTime)
		{
			return (fallbackStart, fallbackEnd);
		}

		var end = isFullDay
			? shift.EndTime
			: shift.StartTime.Add((shift.EndTime - shift.StartTime) / 2);
		return (shift.StartTime, end);
	}
}