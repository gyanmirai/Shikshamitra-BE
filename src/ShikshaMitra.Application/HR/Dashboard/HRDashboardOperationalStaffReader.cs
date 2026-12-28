using ShikshaMitra.HR.WorkShifts;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Common;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.TenantSettings;
using ShikshaMitra.TenantSettings.EducationBoards;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;

namespace ShikshaMitra.HR.Dashboard;

public class HRDashboardOperationalStaffReader(
	HrEmployeeScopeQueryService scopeQuery,
	IEmployeeAttendanceRepository attendanceRepository,
	IEmployeeLeaveRepository leaveRepository,
	Lazy<EmployeeShiftResolver> shiftResolver,
	Lazy<IRepository<EducationMediumStage, Guid>> stageRepository,
	HRDashboardCalendarReader calendarReader,
	IAsyncQueryableExecuter executer) : ITransientDependency
{
	/// <summary>Everyone in the caller's scope, whatever their status or dates.</summary>
	internal Task<IQueryable<Employee>> BuildStaffQueryAsync(UserScopeContext scope) => scopeQuery.BuildScopedEmployeeQueryAsync(scope);

	internal async Task<List<DashboardEmployee>> ReadStaffAsync(UserScopeContext scope) =>
		await executer.ToListAsync((await BuildStaffQueryAsync(scope)).Select(DashboardEmployee.Projection));

	internal async Task<DashboardStaffPopulation> LoadPopulationAsync(
		HRDashboardStaffInput input, UserScopeContext scope, DateOnly date)
	{
		var all = await LoadEmployeesAsync(scope, date, date, stageId: input.EducationMediumStageId);
		var search = input.Search?.Trim();
		var department = input.Department?.Trim();
		var candidates = all.Where(x =>
			(!input.IsTeaching.HasValue || (x.EmployeeGroup == EmployeeGroupType.Teaching) == input.IsTeaching.Value) &&
			(string.IsNullOrEmpty(department) || string.Equals(x.Department, department, StringComparison.OrdinalIgnoreCase)) &&
			(string.IsNullOrEmpty(search) || HRDashboardDailyStatusProjection.MatchesSearch(StaffName(x), x.EmployeeCode, search))).ToList();
		if (candidates.Count == 0) return new([], [], [], []);
		var effectiveShifts = await shiftResolver.Value.ForDateAsync(candidates.Select(x => x.Id), date);
		var employees = input.ShiftId.HasValue
			? candidates.Where(x => effectiveShifts.GetValueOrDefault(x.Id)?.Id == input.ShiftId).ToList()
			: candidates;
		var stageIdsByEmployee = await scopeQuery.BuildEmployeeStageLookupAsync(employees.Select(x => x.Id));
		var allowedStages = HrUserScopeAccess.HasHrWideAccess(scope)
			? null : (await scopeQuery.GetAccessibleStageIdsAsync(scope)).ToHashSet();
		var displayStageIds = stageIdsByEmployee.Values.SelectMany(x => x)
			.Where(id => allowedStages == null || allowedStages.Contains(id)).Distinct().ToList();
		var shiftNames = effectiveShifts.ToDictionary(x => x.Key, x => x.Value.ShiftName);
		if (displayStageIds.Count == 0) return new(employees, stageIdsByEmployee, [], shiftNames);
		var stageQuery = await stageRepository.Value.GetQueryableAsync();
		var selectedDay = date.ToDateTime(TimeOnly.MinValue);
		var stageRows = await executer.ToListAsync(stageQuery.Where(x => displayStageIds.Contains(x.Id) &&
			x.EducationMedium.EducationBoard.AcademicYear.StartDate <= selectedDay &&
			x.EducationMedium.EducationBoard.AcademicYear.EndDate >= selectedDay)
			.Select(x => new { x.Id, x.Name, Medium = x.EducationMedium.Name, Board = x.EducationMedium.EducationBoard.Type }));
		var stageNames = stageRows.ToDictionary(x => x.Id, x => $"{x.Board} / {x.Medium} / {x.Name}");
		return new(employees, stageIdsByEmployee, stageNames, shiftNames);
	}

	internal async Task<List<DashboardEmployee>> LoadEmployeesAsync(
		UserScopeContext scope, DateOnly start, DateOnly end, Guid? academicYearId = null, Guid? stageId = null)
	{
		var query = await scopeQuery.BuildScopedEmployeeQueryAsync(scope, new HrEmployeeScopeOptions
		{
			ActiveOnOrAfter = start,
			JoinedOnOrBefore = end,
			TreatNullStatusAsActive = true,
			AcademicYearId = academicYearId,
			EducationMediumStageId = stageId
		});
		return await executer.ToListAsync(query.Select(DashboardEmployee.Projection));
	}

	internal async Task<List<HRDashboardStaffDto>> ReadDayAsync(DashboardStaffPopulation population, DateOnly date)
	{
		var days = await ReadClassifiedDaysAsync(new() { [date] = population.Employees });
		return days[date].Select(day => new HRDashboardStaffDto
		{
			EmployeeId = day.Employee.Id,
			Name = StaffName(day.Employee),
			EmployeeCode = day.Employee.EmployeeCode ?? "",
			IsTeaching = day.Employee.EmployeeGroup == EmployeeGroupType.Teaching,
			Department = day.Employee.Department,
			Stages = population.StageIds.GetValueOrDefault(day.Employee.Id, []).Where(population.StageNames.ContainsKey)
				.Select(x => new HRDashboardOptionDto { Id = x, Name = population.StageNames[x] }).ToList(),
			ShiftName = population.ShiftNamesByEmployee.GetValueOrDefault(day.Employee.Id),
			Status = day.Status,
			ApprovedLeaveCoverage = day.LeaveCoverage,
			Source = day.Record?.Source.ToString(),
			TimeIn = day.Record?.TimeIn,
			TimeOut = day.Record?.TimeOut,
			ReviewFlags = day.Flags
		}).ToList();
	}

	internal async Task<Dictionary<DateOnly, List<DashboardAttendanceDay>>> ReadClassifiedDaysAsync(
		Dictionary<DateOnly, List<DashboardEmployee>> employeesByDate)
	{
		var dates = employeesByDate.Keys.Order().ToList();
		var employees = employeesByDate.Values.SelectMany(x => x).DistinctBy(x => x.Id).ToList();
		if (employees.Count == 0) return dates.ToDictionary(date => date, _ => new List<DashboardAttendanceDay>());
		var ids = employees.Select(x => x.Id).ToList();
		var start = dates[0];
		var end = dates[^1];
		using var tracking = attendanceRepository.DisableTracking();
		var attendanceQuery = await attendanceRepository.GetQueryableAsync();
		var attendance = await executer.ToListAsync(attendanceQuery.Where(x => ids.Contains(x.EmployeeId) &&
			x.AttendanceDate >= start && x.AttendanceDate <= end)
			.Select(x => new DashboardMark(x.Id, x.EmployeeId, x.AttendanceDate, x.StatusType, x.Source,
				x.TimeIn, x.TimeOut, x.LastModificationTime ?? x.CreationTime)));
		var attendanceLookup = DashboardMark.Index(attendance);
		var leaveQuery = await leaveRepository.GetQueryableAsync();
		var leaves = await executer.ToListAsync(leaveQuery.Where(x => ids.Contains(x.EmployeeId) &&
			x.Status == EmployeeLeaveStatusType.Approved && x.StartDateOnly <= end && x.EndDateOnly >= start)
			.Select(x => new { x.EmployeeId, x.StartDateOnly, x.EndDateOnly, x.HalfDay }));
		var leaveLookup = leaves.ToLookup(x => x.EmployeeId);
		var calendars = await calendarReader.ReadAsync(employees, dates);
		var result = new Dictionary<DateOnly, List<DashboardAttendanceDay>>();
		foreach (var date in dates)
		{
			var rows = new List<DashboardAttendanceDay>(employeesByDate[date].Count);
			foreach (var employee in employeesByDate[date].Where(x => x.IsEligible(date, date)))
			{
				attendanceLookup.TryGetValue((employee.Id, date), out var recorded);
				var calendar = calendars.Find(employee.Id, date);
				var fullLeave = false;
				var halfLeave = false;
				foreach (var leave in leaveLookup[employee.Id])
				{
					if (leave.StartDateOnly > date || leave.EndDateOnly < date) continue;
					if (leave.HalfDay) halfLeave = true;
					else fullLeave = true;
				}
				var incomplete = recorded != null && recorded.Source is AttendanceRecordSource.Integration or AttendanceRecordSource.CsvImport &&
					(recorded.TimeIn.HasValue != recorded.TimeOut.HasValue);
				var (status, flags) = HRDashboardDailyStatusProjection.Classify(recorded?.StatusType, fullLeave, halfLeave, calendar.IsWorkingDay, incomplete);
				if (recorded?.HasConflict == true)
					flags.Add(new(HRDashboardReviewFlagCode.ConflictingAttendanceRecords, "Attendance records disagree for this date."));
				rows.Add(new(employee, recorded, status,
					fullLeave ? HRDashboardLeaveCoverage.FullDay : halfLeave ? HRDashboardLeaveCoverage.HalfDay : null, flags));
			}
			result[date] = rows;
		}
		return result;
	}

	internal static string StaffName(DashboardEmployee employee) =>
		string.Join(" ", new[] { employee.FirstName, employee.MiddleName, employee.LastName }
			.Where(x => !string.IsNullOrWhiteSpace(x)));
}

internal sealed record DashboardAttendanceDay(
	DashboardEmployee Employee, DashboardMark? Record, HRDashboardDailyStatus Status,
	HRDashboardLeaveCoverage? LeaveCoverage, List<HRDashboardReviewFlagDto> Flags);

internal sealed record DashboardStaffPopulation(
	List<DashboardEmployee> Employees,
	Dictionary<Guid, List<Guid>> StageIds, Dictionary<Guid, string> StageNames, Dictionary<Guid, string> ShiftNamesByEmployee);

internal sealed record DashboardMark(Guid Id, Guid EmployeeId, DateOnly Date, EmployeeAttendanceStatusType StatusType,
	AttendanceRecordSource Source, DateTimeOffset? TimeIn, DateTimeOffset? TimeOut, DateTime ChangedAt)
{
	internal bool HasConflict { get; private init; }

	internal static Dictionary<(Guid, DateOnly), DashboardMark> Index(List<DashboardMark> marks)
	{
		var result = new Dictionary<(Guid, DateOnly), DashboardMark>(marks.Count);
		foreach (var mark in marks)
		{
			var key = (mark.EmployeeId, mark.Date);
			if (result.TryAdd(key, mark)) continue;

			// Preserve historical duplicates' review flag regardless of which record wins.
			var previous = result[key];
			var latest = mark.ChangedAt > previous.ChangedAt ||
				(mark.ChangedAt == previous.ChangedAt && mark.Id.CompareTo(previous.Id) < 0) ? mark : previous;
			result[key] = latest with { HasConflict = previous.HasConflict || previous.StatusType != mark.StatusType };
		}
		return result;
	}
}
