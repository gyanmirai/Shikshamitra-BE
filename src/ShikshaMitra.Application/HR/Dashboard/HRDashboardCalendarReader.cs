using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Groups;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.RunPayroll;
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
	IRepository<PayrollPolicy, Guid> payrollPolicyRepository,
	IRepository<WorkCalendarPolicy, Guid> calendarRepository,
	WorkCalendarHolidayResolver holidayResolver,
	StaffHolidayReader staffHolidays,
	IGroupRepository groupRepository,
	IAsyncQueryableExecuter executer) : ITransientDependency
{
	/// <summary>
	/// Follows <see cref="StaffHolidayReader"/>: a day off in the attendance calendar still needs a mark
	/// when the person's payroll calendar schedules it.
	/// </summary>
	internal async Task<DashboardCalendar> ReadAsync(List<DashboardEmployee> employees, List<DateOnly> dates)
	{
		if (employees.Count == 0) return DashboardCalendar.Empty;
		var start = dates.First().ToDateTime(TimeOnly.MinValue);
		var end = dates.Last().ToDateTime(TimeOnly.MinValue);
		// Payroll takes the policy in force at the end of the month, which can belong to the next academic year.
		var payrollEnd = PayrollRunRules.GetPayrollPolicyResolutionDate(end.Year, end.Month);
		var policyQuery = (await policyRepository.GetQueryableAsync()).Where(x => x.Status == HrPolicyStatus.Active)
			.Select(x => new { x.Id, x.AcademicYearId, x.WorkCalendarPolicyId, x.IsDefault, CaptureMode = (AttendanceCaptureMode?) x.CaptureMode })
			.Concat((await payrollPolicyRepository.GetQueryableAsync()).Where(x => x.Status == HrPolicyStatus.Active)
				.Select(x => new { x.Id, x.AcademicYearId, x.WorkCalendarPolicyId, x.IsDefault, CaptureMode = (AttendanceCaptureMode?) null }));
		// One row per active policy, and one without a policy for a year that has none. Only attendance policies have a capture mode.
		var rows = await executer.ToListAsync(
			from year in (await yearRepository.GetQueryableAsync()).Where(x => x.StartDate <= payrollEnd && x.EndDate >= start)
			join policy in policyQuery on year.Id equals policy.AcademicYearId into policiesOfYear
			from policy in policiesOfYear.DefaultIfEmpty()
			select new { Year = new { year.Id, year.StartDate, year.EndDate }, Policy = policy });
		var years = rows.Select(x => x.Year).DistinctBy(x => x.Id).ToList();
		var yearIds = years.Select(x => x.Id).ToList();
		var policies = rows.Where(x => x.Policy?.CaptureMode != null).Select(x => x.Policy!).ToList();
		if (policies.Count == 0) return DashboardCalendar.Empty;

		var employeeKeys = employees.Select(x => x.Id.ToString("D")).ToList();
		using var tracking = assignmentRepository.DisableTracking();
		var assignmentQuery = await assignmentRepository.GetQueryableAsync();
		var assignments = await executer.ToListAsync(assignmentQuery.Where(x =>
			yearIds.Contains(x.AcademicYearId) && x.IsActive &&
			(x.TargetType == HrPolicyAssignmentTargetType.Group || employeeKeys.Contains(x.TargetKey)) &&
			x.EffectiveFrom <= payrollEnd && (!x.EffectiveTo.HasValue || x.EffectiveTo >= start)));
		var groups = await LoadAssignedGroupsAsync(assignments);
		var groupKeys = AttendanceCaptureModeReadLookup.BuildGroupKeysByEmployeeYear(employees, groups);
		var timelines = await AttendanceCaptureModeReadLookup.LoadTimelinesAsync(
			groupRepository, groups.Keys, employees.Select(x => x.Id).ToArray(), dates.Min(), groupKeys);
		var index = new AttendanceAssignmentIndex(assignments, groupKeys, timelines);
		var calendarIds = rows.Where(x => x.Policy != null).Select(x => x.Policy!.WorkCalendarPolicyId).Distinct().ToList();
		var calendars = await holidayResolver.GetPeriodsAsync(
			(await calendarRepository.GetQueryableAsync()).Where(x => x.Status == HrPolicyStatus.Active && calendarIds.Contains(x.Id)),
			dates.First(), dates.Last());
		if (calendars.Count == 0) return DashboardCalendar.Empty;
		var policyById = policies.ToDictionary(x => x.Id, x => new DashboardPolicy(x.AcademicYearId, x.WorkCalendarPolicyId, x.CaptureMode!.Value));
		var defaults = policies.Where(x => x.IsDefault).GroupBy(x => x.AcademicYearId)
			.Where(x => x.Count() == 1).ToDictionary(x => x.Key, x => policyById[x.Single().Id]);
		var yearByDate = new Dictionary<DateOnly, Guid>();

		foreach (var date in dates)
		{
			var day = date.ToDateTime(TimeOnly.MinValue);
			var matchingYears = years.Where(x => x.StartDate <= day && x.EndDate >= day).ToList();
			if (matchingYears.Count == 1) yearByDate[date] = matchingYears[0].Id;
		}
		var calendar = new DashboardCalendar(yearByDate, index, policyById, defaults, calendars);
		var payrollById = rows.Where(x => x.Policy != null && x.Policy.CaptureMode == null).Select(x => x.Policy!).ToDictionary(x => x.Id);
		var payrollDefaults = payrollById.Values.Where(x => x.IsDefault).GroupBy(x => x.AcademicYearId)
			.Where(x => x.Count() == 1).ToDictionary(x => x.Key, x => x.Single());
		calendar.PayrollWorkingDays = await staffHolidays.ReadPayrollWorkingDaysAsync(dates.SelectMany(date => employees
			.Where(x => calendar.Find(x.Id, date).IsWorkingDay == false && PayrollCalendarWorks(x.Id, date))
			.Select(x => ((IEmployeeGroupCandidate) x, date))).ToList());
		return calendar;

		// Payroll cannot open a day that its own calendar has off, so only these days need the register's full rule.
		bool PayrollCalendarWorks(Guid employeeId, DateOnly date)
		{
			var monthEnd = PayrollRunRules.GetPayrollPolicyResolutionDate(date.Year, date.Month);
			return years.Where(x => x.StartDate <= monthEnd && x.EndDate >= monthEnd).Any(year =>
			{
				var assignment = index.Select(employeeId, year.Id, DateOnly.FromDateTime(monthEnd));
				var policy = assignment == null ? payrollDefaults.GetValueOrDefault(year.Id) : payrollById.GetValueOrDefault(assignment.PayrollPolicyId);
				return policy != null && calendars.TryGetValue(policy.WorkCalendarPolicyId, out var period) && period.IsWorkingDay(date);
			});
		}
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
	Dictionary<Guid, WorkCalendarPeriod> calendars)
{
	internal static readonly DashboardCalendar Empty = new([], new([], []), [], [], []);

	/// <summary>Days off in the attendance calendar that the person's payroll calendar still schedules.</summary>
	internal HashSet<(Guid EmployeeId, DateOnly Date)> PayrollWorkingDays { get; set; } = [];

	/// <summary>Has no values when the staff member has no single active policy and calendar for the date.</summary>
	internal DashboardCalendarDay Find(Guid employeeId, DateOnly date)
	{
		if (!yearByDate.TryGetValue(date, out var yearId)) return default;
		var assignment = index.Select(employeeId, yearId, date);
		var policy = assignment == null ? defaults.GetValueOrDefault(yearId) : policyById.GetValueOrDefault(assignment.AttendancePolicyId);
		if (policy == null || policy.AcademicYearId != yearId ||
			!calendars.TryGetValue(policy.WorkCalendarPolicyId, out var period) || period.Calendar.AcademicYearId != yearId ||
			(period.Calendar.EffectiveFrom.HasValue && DateOnly.FromDateTime(period.Calendar.EffectiveFrom.Value) > date) ||
			(period.Calendar.EffectiveTo.HasValue && DateOnly.FromDateTime(period.Calendar.EffectiveTo.Value) < date)) return default;
		return new(period.IsWorkingDay(date) || PayrollWorkingDays.Contains((employeeId, date)), policy.CaptureMode);
	}
}

internal readonly record struct DashboardCalendarDay(bool? IsWorkingDay, AttendanceCaptureMode? CaptureMode);
