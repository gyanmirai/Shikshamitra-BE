using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Students.Attendance;
using ShikshaMitra.Students.Records;
using ShikshaMitra.TenantSettings.AcademicYears;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Validation;

namespace ShikshaMitra.Students.Dashboard;

[RemoteService(false)]
public class StudentStaffDashboardReader(StudentDirectoryOptionsService directoryOptions,
	StudentDirectoryQueryService directory, StudentLeaveAppService leave, AttendanceWorkspaceAccessService attendanceAccess,
	AttendanceDailyRegisterProjection registers, AttendancePolicyResolver attendancePolicies) : ApplicationService
{
	public async Task<StudentStaffDashboardDto> ReadAsync(StudentModuleDashboardContextDto context, AcademicYear year,
		StudentModuleDashboardFilter filter, DateOnly? date)
	{
		bool Has(string id) => context.Links.Any(link => link.Id == id);
		var canReadDirectory = Has("directory");
		var canReadLeave = Has("leave");
		var canReadAttendance = Has("attendance");
		if (!canReadDirectory && !canReadLeave && !canReadAttendance) return new();

		var directoryHierarchy = await directoryOptions.GetAsync(year.Id);
		if (!directoryHierarchy.AcademicYears.Any(option => option.Id == year.Id)) return new();
		var attendancePaths = canReadAttendance
			? (await attendanceAccess.AssignedClassesAsync(year.Id)).Select(item => (item.StandardId, item.DivisionId)).ToHashSet()
			: [];
		var options = ToFilters(directoryHierarchy);
		if (!canReadDirectory && !canReadLeave) RestrictToAttendanceAssignments(options, attendancePaths);

		var boards = options.Boards.Where(item => !filter.BoardId.HasValue || item.Id == filter.BoardId).ToDictionary(item => item.Id);
		var mediums = options.Mediums.Where(item => item.ParentId.HasValue && boards.ContainsKey(item.ParentId.Value)
			&& (!filter.MediumId.HasValue || item.Id == filter.MediumId)).ToDictionary(item => item.Id);
		var standards = options.Standards.Where(item => item.ParentId.HasValue && mediums.ContainsKey(item.ParentId.Value)
			&& (!filter.StandardId.HasValue || item.Id == filter.StandardId)).ToDictionary(item => item.Id);
		var divisions = options.Divisions.Where(item => item.ParentId.HasValue && standards.ContainsKey(item.ParentId.Value)
			&& (!filter.DivisionId.HasValue || item.Id == filter.DivisionId)).ToLookup(item => item.ParentId!.Value);

		// Keep the authorized selectors available if a saved selection was removed or an incompatible filter was supplied.
		if (filter.BoardId.HasValue && boards.Count == 0 || filter.MediumId.HasValue && mediums.Count == 0 ||
			filter.StandardId.HasValue && standards.Count == 0 || filter.DivisionId.HasValue && divisions.Count == 0)
			return new() { Options = options };

		// The owning screens need the full hierarchy to restore the selected class and division.
		var selectedStandardId = filter.StandardId ?? (filter.DivisionId.HasValue ? divisions.Single().Key : (Guid?)null);
		if (selectedStandardId.HasValue)
		{
			var medium = mediums[standards[selectedStandardId.Value].ParentId!.Value];
			filter = filter with { BoardId = medium.ParentId, MediumId = medium.Id, StandardId = selectedStandardId };
		}

		var listedStandards = options.Standards.Where(standard => divisions.Contains(standard.Id)).ToList();
		var duplicateNames = listedStandards.GroupBy(standard => standard.Name, StringComparer.OrdinalIgnoreCase)
			.Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
		var stages = directoryHierarchy.Stages.ToDictionary(stage => stage.Id, stage => stage.Name);

		var result = new StudentStaffDashboardDto
		{
			Options = options,
			Rows = listedStandards.SelectMany(standard =>
			{
				var medium = mediums[standard.ParentId!.Value];
				var board = boards[medium.ParentId!.Value];
				var className = standard.Name;
				if (duplicateNames.Contains(className))
				{
					var contextNames = new[] { board.Name, medium.Name, stages.GetValueOrDefault(standard.StageId ?? Guid.Empty) };
					className = $"{className} · {string.Join(" / ", contextNames.Where(name => !string.IsNullOrWhiteSpace(name)))}";
				}
				return divisions[standard.Id].Select(division =>
					new StudentStaffDashboardRowDto(board.Id, medium.Id, standard.Id, division.Id, className, division.Name));
			}).ToList()
		};
		if (canReadDirectory)
			await ReadDirectoryAsync(result, filter);
		if (canReadLeave)
		{
			var counts = await leave.GetStatusCountsAsync(new GetStudentLeaveListInput
			{
				AcademicYearId = year.Id, BoardId = filter.BoardId, EducationMediumId = filter.MediumId,
				StandardId = filter.StandardId, DivisionId = filter.DivisionId
			});
			result.PendingLeave = checked((int)counts.PendingCount);
			result.LeaveHref = filter.Link("/student/attendance/leave-absent?leaveStatus=pending", "pending");
		}
		if (canReadAttendance)
			await ReadAttendanceAsync(result, year, attendancePaths, date);
		return result;
	}

	private async Task ReadDirectoryAsync(StudentStaffDashboardDto result, StudentModuleDashboardFilter filter)
	{
		var request = new StudentDirectoryRequest
		{
			Population = "Active", ActiveEnrollmentOnly = true, AcademicYearId = filter.YearId,
			BoardId = filter.BoardId, MediumId = filter.MediumId, StandardId = filter.StandardId, DivisionId = filter.DivisionId
		};
		var active = await directory.GetPopulationAsync(request);
		result.ActiveStudents = await AsyncExecuter.CountAsync(active);
		result.DirectoryHref = filter.Link("/student/records/directory?population=Active", "class-strength");
		if (result.Rows.Count == 0) return;

		var enrollments = await directory.GetScopedActiveEnrollmentsAsync(request);
		var counts = await AsyncExecuter.ToListAsync(enrollments
			.Where(item => item.StandardId.HasValue && item.DivisionId.HasValue && active.Any(student => student.Id == item.StudentId))
			.GroupBy(item => new { item.StandardId, item.DivisionId })
			.Select(group => new { group.Key.StandardId, group.Key.DivisionId, Count = group.Select(item => item.StudentId).Distinct().Count() }));
		var byDivision = counts.ToDictionary(item => (item.StandardId!.Value, item.DivisionId!.Value), item => item.Count);
		foreach (var row in result.Rows)
			row.StudentCount = byDivision.GetValueOrDefault((row.StandardId, row.DivisionId));
	}

	private async Task ReadAttendanceAsync(StudentStaffDashboardDto result, AcademicYear year,
		HashSet<(Guid StandardId, Guid DivisionId)> assigned, DateOnly? requestedDate)
	{
		var now = Clock.Now;
		var policy = await attendancePolicies.ResolveAsync(year.Id, now.Date);
		var today = DateOnly.FromDateTime(AttendanceSchoolDate.Today(policy.Options, now));
		var date = requestedDate ?? today;
		if (date > today)
			throw new AbpValidationException("Choose today or an earlier attendance date.",
				[new ValidationResult("Choose today or an earlier attendance date.", ["date"])]);
		var summary = new StudentStaffDashboardAttendanceDto { SchoolDate = date, SchoolToday = today };
		result.Attendance = summary;
		var schoolDate = date.ToDateTime(TimeOnly.MinValue);
		if (schoolDate < year.StartDate.Date || schoolDate > year.EndDate.Date)
		{
			summary.Availability = "outsideYear";
			return;
		}

		var readable = result.Rows.Where(row => assigned.Contains((row.StandardId, row.DivisionId))).ToList();
		var states = (await registers.ReadAsync(year.Id, readable.Select(row => (row.StandardId, row.DivisionId)).ToArray(), schoolDate))
			.ToDictionary(state => (state.StandardId, state.DivisionId));
		var datePath = $"/student/attendance/take-attendance?date={date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}";
		foreach (var row in readable)
		{
			var state = states[(row.StandardId, row.DivisionId)];
			var status = state.ExpectedStudents == 0 && state.Status is not ("submitted" or "review") ? "notScheduled" : state.Status;
			row.RegisterStatus = status;
			if (status != "notScheduled")
				row.RegisterHref = new StudentModuleDashboardFilter(year.Id, row.BoardId, row.MediumId, row.StandardId, row.DivisionId).Link(datePath);
		}
		summary.Submitted = readable.Count(row => row.RegisterStatus is "submitted" or "review");
		summary.Draft = readable.Count(row => row.RegisterStatus == "draft");
		summary.Missing = readable.Count(row => row.RegisterStatus == "missing");
		if (summary.Expected > 0) summary.Availability = "available";
	}

	private static StudentModuleDashboardFiltersDto ToFilters(StudentDirectoryOptionsDto options) =>
		new() { Boards = options.Boards, Mediums = options.Mediums, Standards = options.Standards, Divisions = options.Divisions };

	private static void RestrictToAttendanceAssignments(StudentModuleDashboardFiltersDto options,
		HashSet<(Guid StandardId, Guid DivisionId)> assigned)
	{
		options.Divisions = options.Divisions.Where(item => item.ParentId.HasValue && assigned.Contains((item.ParentId.Value, item.Id))).ToList();
		var standards = options.Divisions.Select(item => item.ParentId).ToHashSet();
		options.Standards = options.Standards.Where(item => standards.Contains(item.Id)).ToList();
		var mediums = options.Standards.Select(item => item.ParentId).ToHashSet();
		options.Mediums = options.Mediums.Where(item => mediums.Contains(item.Id)).ToList();
		var boards = options.Mediums.Select(item => item.ParentId).ToHashSet();
		options.Boards = options.Boards.Where(item => boards.Contains(item.Id)).ToList();
	}
}
