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
	internal async Task<DashboardCalendar> ReadAsync(List<DashboardEmployee> employees, List<DateOnly> dates)
	{
		if (employees.Count == 0) return DashboardCalendar.Empty;
		var start = dates.First().ToDateTime(TimeOnly.MinValue);
		var end = dates.Last().ToDateTime(TimeOnly.MinValue);
		var policyQuery = (await policyRepository.GetQueryableAsync()).Where(x => x.Status == HrPolicyStatus.Active);
		var calendarQuery = (await calendarRepository.GetQueryableAsync()).Where(x => x.Status == HrPolicyStatus.Active);
		// One row per active policy, and one without a policy for a year that has none.
		var rows = await executer.ToListAsync(
			from year in (await yearRepository.GetQueryableAsync()).Where(x => x.StartDate <= end && x.EndDate >= start)
			join policy in policyQuery on year.Id equals policy.AcademicYearId into policiesOfYear
			from policy in policiesOfYear.DefaultIfEmpty()
			join calendar in calendarQuery on policy!.WorkCalendarPolicyId equals calendar.Id into calendarsOfPolicy
			from calendar in calendarsOfPolicy.DefaultIfEmpty()
			select new
			{
				Year = new { year.Id, year.StartDate, year.EndDate },
				Policy = policy == null ? null : new { policy.Id, policy.AcademicYearId, policy.WorkCalendarPolicyId, policy.IsDefault, policy.CaptureMode },
				Calendar = calendar
			});
		var years = rows.Select(x => x.Year).DistinctBy(x => x.Id).ToList();
		var yearIds = years.Select(x => x.Id).ToList();
		var policies = rows.Where(x => x.Policy != null).Select(x => x.Policy!).ToList();
		if (policies.Count == 0) return DashboardCalendar.Empty;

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
		var calendars = rows.Select(x => x.Calendar).OfType<WorkCalendarPolicy>()
			.Where(x => yearIds.Contains(x.AcademicYearId)).DistinctBy(x => x.Id).ToDictionary(x => x.Id);
		if (calendars.Count == 0) return DashboardCalendar.Empty;
		var calendarIds = calendars.Keys.ToList();
		var holidayQuery = await holidayRepository.GetQueryableAsync();
		var holidays = await executer.ToListAsync(holidayQuery.Where(x =>
			calendarIds.Contains(x.WorkCalendarPolicyId) && x.IsIncluded && x.FromDate <= dates.Last() && x.ToDate >= dates.First()));
		var holidaysByCalendar = holidays.ToLookup(x => x.WorkCalendarPolicyId);
		var policyById = policies.ToDictionary(x => x.Id, x => new DashboardPolicy(x.AcademicYearId, x.WorkCalendarPolicyId, x.CaptureMode));
		var defaults = policies.Where(x => x.IsDefault).GroupBy(x => x.AcademicYearId)
			.Where(x => x.Count() == 1).ToDictionary(x => x.Key, x => policyById[x.Single().Id]);
		var yearByDate = new Dictionary<DateOnly, Guid>();

		foreach (var date in dates)
		{
			var day = date.ToDateTime(TimeOnly.MinValue);
			var matchingYears = years.Where(x => x.StartDate <= day && x.EndDate >= day).ToList();
			if (matchingYears.Count == 1) yearByDate[date] = matchingYears[0].Id;
		}
		return new(yearByDate, index, policyById, defaults, calendars, holidaysByCalendar);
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
				groups[year.Key] = await groupRepository.GetListForStaffMatchingAsync(year.Key, ids);
		}
		return groups;
	}
}

internal sealed record DashboardPolicy(Guid AcademicYearId, Guid WorkCalendarPolicyId, AttendanceCaptureMode CaptureMode);

/// <summary>Works out a day when it is asked for, so a week for the whole staff needs no table of its own.</summary>
internal sealed class DashboardCalendar(
	Dictionary<DateOnly, Guid> yearByDate, AttendanceAssignmentIndex index,
	Dictionary<Guid, DashboardPolicy> policyById, Dictionary<Guid, DashboardPolicy> defaults,
	Dictionary<Guid, WorkCalendarPolicy> calendars, ILookup<Guid, WorkCalendarHoliday> holidaysByCalendar)
{
	internal static readonly DashboardCalendar Empty =
		new([], new([], []), [], [], [], Array.Empty<WorkCalendarHoliday>().ToLookup(x => x.WorkCalendarPolicyId));

	private readonly Dictionary<(Guid CalendarId, DateOnly Date), bool> _workingDays = [];

	/// <summary>Has no values when the staff member has no single active policy and calendar for the date.</summary>
	internal DashboardCalendarDay Find(Guid employeeId, DateOnly date)
	{
		if (!yearByDate.TryGetValue(date, out var yearId)) return default;
		var assignment = index.Select(employeeId, yearId, date);
		var policy = assignment == null ? defaults.GetValueOrDefault(yearId) : policyById.GetValueOrDefault(assignment.AttendancePolicyId);
		if (policy == null || policy.AcademicYearId != yearId ||
			!calendars.TryGetValue(policy.WorkCalendarPolicyId, out var calendar) || calendar.AcademicYearId != yearId ||
			(calendar.EffectiveFrom.HasValue && DateOnly.FromDateTime(calendar.EffectiveFrom.Value) > date) ||
			(calendar.EffectiveTo.HasValue && DateOnly.FromDateTime(calendar.EffectiveTo.Value) < date)) return default;
		if (!_workingDays.TryGetValue((calendar.Id, date), out var working))
		{
			var holiday = holidaysByCalendar[calendar.Id].Any(x => x.FromDate <= date && x.ToDate >= date);
			var weeklyOff = EmployeeDashboardProjection.IsWeeklyOff(date.DayOfWeek, calendar.WeeklyOffPattern, calendar.GetCustomWeeklyOffs());
			_workingDays[(calendar.Id, date)] = working = !holiday && !weeklyOff;
		}
		return new(working, policy.CaptureMode);
	}
}

internal readonly record struct DashboardCalendarDay(bool? IsWorkingDay, AttendanceCaptureMode? CaptureMode);
