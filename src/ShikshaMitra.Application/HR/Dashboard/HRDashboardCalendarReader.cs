using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Groups;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.Employees.Dashboard;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.TenantSettings.AcademicYears;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;

namespace ShikshaMitra.HR.Dashboard;

public class HRDashboardCalendarReader(
	IRepository<AcademicYear, Guid> yearRepository,
	IRepository<HrPolicyAssignment, Guid> assignmentRepository,
	IRepository<AttendancePolicy, Guid> policyRepository,
	IRepository<WorkCalendarPolicy, Guid> calendarRepository,
	IRepository<WorkCalendarHoliday, Guid> holidayRepository,
	IGroupRepository groupRepository,
	IAsyncQueryableExecuter executer) : ITransientDependency
{
	internal async Task<Dictionary<(Guid EmployeeId, DateOnly Date), DashboardCalendarDay>> ReadAsync(
		List<DashboardEmployee> employees, List<DateOnly> dates)
	{
		var result = new Dictionary<(Guid, DateOnly), DashboardCalendarDay>();
		if (employees.Count == 0) return result;
		var start = dates.First().ToDateTime(TimeOnly.MinValue);
		var end = dates.Last().ToDateTime(TimeOnly.MinValue);
		var yearQuery = await yearRepository.GetQueryableAsync();
		var years = await executer.ToListAsync(yearQuery.Where(x => x.StartDate <= end && x.EndDate >= start));
		var yearIds = years.Select(x => x.Id).ToList();
		if (yearIds.Count == 0) return result;
		var policyQuery = await policyRepository.GetQueryableAsync();
		var policies = await executer.ToListAsync(policyQuery.Where(x => yearIds.Contains(x.AcademicYearId) && x.Status == HrPolicyStatus.Active));
		if (policies.Count == 0) return result;

		var employeeKeys = employees.Select(x => x.Id.ToString("D")).ToList();
		using var tracking = assignmentRepository.DisableTracking();
		var assignmentQuery = await assignmentRepository.GetQueryableAsync();
		var assignments = await executer.ToListAsync(assignmentQuery.Where(x =>
			yearIds.Contains(x.AcademicYearId) && x.IsActive &&
			(x.TargetType == HrPolicyAssignmentTargetType.Group || employeeKeys.Contains(x.TargetKey)) &&
			x.EffectiveFrom <= end && (!x.EffectiveTo.HasValue || x.EffectiveTo >= start)));
		var groups = await LoadAssignedGroupsAsync(assignments);
		var groupKeys = AttendanceCaptureModeReadLookup.BuildGroupKeysByEmployeeYear(employees, groups);
		var timelines = await AttendanceCaptureModeReadLookup.LoadTimelinesAsync(
			groupRepository, groups.Keys, employees.Select(x => x.Id).ToArray(), dates.Min(), groupKeys);
		var index = new AttendanceAssignmentIndex(assignments, groupKeys, timelines);
		var activeCalendarIds = policies.Select(x => x.WorkCalendarPolicyId).Distinct().ToList();
		var calendarsQuery = await calendarRepository.GetQueryableAsync();
		var calendars = (await executer.ToListAsync(calendarsQuery.Where(x =>
			yearIds.Contains(x.AcademicYearId) && activeCalendarIds.Contains(x.Id) && x.Status == HrPolicyStatus.Active))).ToDictionary(x => x.Id);
		if (calendars.Count == 0) return result;
		var calendarIds = calendars.Keys.ToList();
		var holidayQuery = await holidayRepository.GetQueryableAsync();
		var holidays = await executer.ToListAsync(holidayQuery.Where(x =>
			calendarIds.Contains(x.WorkCalendarPolicyId) && x.IsIncluded && x.FromDate <= dates.Last() && x.ToDate >= dates.First()));
		var holidaysByCalendar = holidays.ToLookup(x => x.WorkCalendarPolicyId);
		var policyById = policies.ToDictionary(x => x.Id);
		var defaults = policies.Where(x => x.IsDefault).GroupBy(x => x.AcademicYearId)
			.Where(x => x.Count() == 1).ToDictionary(x => x.Key, x => x.Single());

		foreach (var date in dates)
		{
			var day = date.ToDateTime(TimeOnly.MinValue);
			var matchingYears = years.Where(x => x.StartDate <= day && x.EndDate >= day).ToList();
			if (matchingYears.Count != 1) continue;
			var yearId = matchingYears[0].Id;
			var workingDays = new Dictionary<Guid, bool>();
			foreach (var employee in employees)
			{
				var key = (employee.Id, date);
				var assignment = index.Select(employee.Id, yearId, date);
				var policy = assignment == null ? defaults.GetValueOrDefault(yearId) : policyById.GetValueOrDefault(assignment.AttendancePolicyId);
				if (policy == null || policy.AcademicYearId != yearId ||
					!calendars.TryGetValue(policy.WorkCalendarPolicyId, out var calendar) || calendar.AcademicYearId != yearId ||
					(calendar.EffectiveFrom.HasValue && calendar.EffectiveFrom.Value.Date > day) ||
					(calendar.EffectiveTo.HasValue && calendar.EffectiveTo.Value.Date < day)) continue;
				if (!workingDays.TryGetValue(calendar.Id, out var working))
				{
					var holiday = holidaysByCalendar[calendar.Id].Any(x => x.FromDate <= date && x.ToDate >= date);
					var weeklyOff = EmployeeDashboardProjection.IsWeeklyOff(date.DayOfWeek, calendar.WeeklyOffPattern, calendar.GetCustomWeeklyOffs());
					workingDays[calendar.Id] = working = !holiday && !weeklyOff;
				}
				result[key] = new(working, policy.CaptureMode);
			}
		}
		return result;
	}

	private async Task<Dictionary<Guid, List<Group>>> LoadAssignedGroupsAsync(List<HrPolicyAssignment> assignments)
	{
		var groups = new Dictionary<Guid, List<Group>>();
		foreach (var year in assignments.Where(x => x.TargetType == HrPolicyAssignmentTargetType.Group)
			.GroupBy(x => x.AcademicYearId))
		{
			var ids = year.Select(x => Guid.TryParseExact(x.TargetKey, "D", out var id) ? id : (Guid?) null)
				.OfType<Guid>().Distinct().ToArray();
			if (ids.Length > 0)
				groups[year.Key] = await groupRepository.GetListWithDetailsAsync(year.Key, audienceGroupIds: ids);
		}
		return groups;
	}
}

internal readonly record struct DashboardCalendarDay(bool? IsWorkingDay, AttendanceCaptureMode? CaptureMode);
