using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Students.Attendance;
using ShikshaMitra.TenantSettings.AcademicYears;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Validation;
using P = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Students;

namespace ShikshaMitra.Students.Dashboard;

public partial class StudentModuleDashboardAdminReader
{
	private async Task FillAttendanceAsync(StudentModuleDashboardSectionDto result, StudentModuleDashboardContextDto context,
		StudentModuleDashboardFilter filter, DateOnly? date)
	{
		result.Description = "Expected registers and pending leave in the selected academic scope.";
		if (context.Links.Any(l => l.Id == "attendance"))
			result.AttendanceToday = (await EvaluateRegistersAsync(filter, date, includeStudentMarks: context.Mode is "principal" or "admin",
				includeAdminCoverage: context.Mode == "admin")).Summary;
		if (context.Links.Any(l => l.Id == "leave"))
		{
			var count = await LazyServiceProvider.LazyGetRequiredService<StudentLeaveAppService>().GetStatusCountsAsync(new GetStudentLeaveListInput {
				AcademicYearId = filter.YearId, BoardId = filter.BoardId, EducationMediumId = filter.MediumId, StandardId = filter.StandardId, DivisionId = filter.DivisionId });
			var metric = Metric("leave", "Pending leave requests", checked((int)count.PendingCount), filter.Link("/student/attendance/leave-absent", "pending"), P.Attendance_LeaveAndAbsent.View, "warning");
			result.WorkGroups.Add(metric); result.Metrics.Add(metric);
		}
	}

	public async Task<PagedResultDto<StudentModuleDashboardRegisterDto>> RegistersAsync(
		StudentModuleDashboardFilter filter, int skipCount, int maxResultCount, string? status, DateOnly? date, bool principal = false, bool staff = false)
	{
		var allowedStatus = staff ? status is (null or "all" or "missing" or "not-submitted" or "submitted" or "draft" or "pending") :
			status is (null or "missing") || (principal && status is ("all" or "not-submitted")) ||
			(!principal && status is ("admin-all" or "not-submitted" or "review" or "submitted" or "draft" or "pending"));
		if (skipCount < 0 || maxResultCount is < 1 or > 100 || !allowedStatus)
			throw new BusinessException("Students:Records:InvalidDirectoryQuery");
		var evaluated = await EvaluateRegistersAsync(filter, date, assignedOnly: staff);
		var matching = evaluated.Registers.Where(r => status switch
			{
				"all" => true,
				"admin-all" => true,
				"missing" => r.Status == "missing",
				"not-submitted" => r.Status is "missing" or "draft",
				"review" => r.Status == "review",
				"submitted" => r.Status is "submitted" or "review",
				"draft" => r.Status == "draft",
				"pending" => r.Status is "missing" or "draft" || !staff && r.Status == "review",
				_ => staff ? r.Status is "missing" or "draft" : r.Status != "submitted"
			})
			.OrderBy(r => r.Status == "review" ? 0 : r.Status == "missing" ? 1 : 2)
			.ThenBy(r => r.ClassName).ThenBy(r => r.DivisionName).ThenBy(r => r.DivisionId).ToList();
		var page = matching.Skip(skipCount).Take(maxResultCount).ToList();
		if (principal) await RestrictPrincipalRegisterLinksAsync(filter.YearId, page);
		return new(matching.Count, page);
	}

	internal async Task<IReadOnlyList<StudentModuleDashboardRegisterDto>> ReadTaskRegistersAsync(StudentModuleDashboardFilter filter, DateOnly date,
		StudentDashboardTaskDates dates, StudentModuleDashboardFiltersDto? filters, bool principal, bool assignedOnly)
	{
		var registers = (await EvaluateRegistersAsync(filter, date, assignedOnly: assignedOnly, dates: dates, filters: filters)).Registers;
		if (principal) await RestrictPrincipalRegisterLinksAsync(filter.YearId, registers);
		return registers;
	}

	private async Task RestrictPrincipalRegisterLinksAsync(Guid yearId, IReadOnlyCollection<StudentModuleDashboardRegisterDto> registers)
	{
		if (registers.Count == 0) return;
		var access = LazyServiceProvider.LazyGetRequiredService<AttendanceWorkspaceAccessService>();
		if (await access.IsAdminAsync()) return;
		var assigned = (await access.AssignedClassesAsync(yearId)).Select(item => (item.StandardId, item.DivisionId)).ToHashSet();
		foreach (var register in registers.Where(row => !assigned.Contains((row.StandardId, row.DivisionId))))
			register.Href = "";
	}

	private async Task<(StudentModuleDashboardAttendanceTodayDto Summary, List<StudentModuleDashboardRegisterDto> Registers)> EvaluateRegistersAsync(
		StudentModuleDashboardFilter filter, DateOnly? requestedDate, bool includeStudentMarks = false, bool includeAdminCoverage = false, bool assignedOnly = false,
		StudentDashboardTaskDates? dates = null, StudentModuleDashboardFiltersDto? filters = null)
	{
		const string attendancePath = "/student/attendance/take-attendance";
		dates ??= await StudentDashboardTaskDates.ResolveAsync(LazyServiceProvider.LazyGetRequiredService<AttendancePolicyResolver>(), filter.YearId, Clock.Now);
		var today = dates.SchoolDate;
		var schoolDate = requestedDate ?? today;
		if (schoolDate > today)
			throw new AbpValidationException("Choose today or an earlier attendance date.",
				[new ValidationResult("Choose today or an earlier attendance date.", ["date"])]);

		var date = schoolDate.ToDateTime(TimeOnly.MinValue);
		var datePath = $"{attendancePath}?date={schoolDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}";
		var summary = new StudentModuleDashboardAttendanceTodayDto { SchoolDate = date, SchoolToday = today, TimeZone = dates.TimeZone,
			Href = filter.Link(includeStudentMarks && !includeAdminCoverage ? datePath + "&status=all" : datePath, "pending-registers"),
			MissingHref = filter.Link(datePath + "&status=missing", "pending-registers") };
		var year = await LazyServiceProvider.LazyGetRequiredService<IRepository<AcademicYear, Guid>>().GetAsync(y => y.Id == filter.YearId && y.TenantId == CurrentTenant.Id);
		var registers = new List<StudentModuleDashboardRegisterDto>();
		if (date < year.StartDate.Date || date > year.EndDate.Date) { summary.Availability = "outsideYear"; return (summary, registers); }
		if (filters == null)
		{
			var hierarchy = await Options.GetDashboardOptionsAsync(filter.YearId);
			filters = new() { Mediums = hierarchy.Mediums, Standards = hierarchy.Standards, Divisions = hierarchy.Divisions };
		}
		var mediumIds = filters.Mediums.Where(m => !filter.BoardId.HasValue || m.ParentId == filter.BoardId).Select(m => m.Id).ToHashSet();
		var standards = filters.Standards.Where(s => mediumIds.Contains(s.ParentId!.Value) && (!filter.MediumId.HasValue || s.ParentId == filter.MediumId) &&
			(!filter.StandardId.HasValue || s.Id == filter.StandardId)).ToDictionary(s => s.Id);
		var divisions = filters.Divisions.Where(d => d.ParentId.HasValue && standards.ContainsKey(d.ParentId.Value) && (!filter.DivisionId.HasValue || d.Id == filter.DivisionId));
		if (assignedOnly)
		{
			var access = LazyServiceProvider.LazyGetRequiredService<AttendanceWorkspaceAccessService>();
			var assigned = (await access.AssignedClassesAsync(filter.YearId)).Select(item => (item.StandardId, item.DivisionId)).ToHashSet();
			divisions = divisions.Where(d => assigned.Contains((d.ParentId!.Value, d.Id)));
		}
		var divisionList = divisions.ToDictionary(d => d.Id);
		var states = await LazyServiceProvider.LazyGetRequiredService<AttendanceDailyRegisterProjection>().ReadAsync(filter.YearId,
			divisionList.Values.Select(d => (d.ParentId!.Value, d.Id)).ToArray(), date, includeStudentMarks);
		foreach (var state in states)
		{
			summary.Provisional |= state.Provisional;
			if (state.ExpectedStudents == 0 && !(assignedOnly && state.Status is ("submitted" or "review"))) continue;
			registers.Add(new() { StandardId = state.StandardId, DivisionId = state.DivisionId, ClassName = standards[state.StandardId].Name,
				DivisionName = divisionList[state.DivisionId].Name, Date = date, Status = state.Status,
				Href = (filter with { StandardId = state.StandardId, DivisionId = state.DivisionId }).Link(datePath) });
		}
		summary.Expected = registers.Count; summary.Missing = registers.Count(r => r.Status == "missing"); summary.Draft = registers.Count(r => r.Status == "draft");
		summary.Submitted = registers.Count(r => r.Status is "submitted" or "review"); summary.Review = registers.Count(r => r.Status == "review");
		if (registers.Count == 0) summary.Availability = "noExpected";
		else if (includeStudentMarks)
		{
			// Identical saved marks count once. Conflicts need review before they can be summarized.
			var expectedStudents = states.SelectMany(state => state.ExpectedStudentIds).ToHashSet();
			var marks = states.Where(state => state.ExpectedStudents > 0).SelectMany(state => state.StudentMarks)
				.Where(mark => !includeAdminCoverage || expectedStudents.Contains(mark.StudentId)).Distinct()
				.GroupBy(mark => mark.StudentId).Where(group => group.Count() == 1).Select(group => group.Single()).ToList();
			summary.StudentAttendance = new(marks.Count(mark => mark.Status == AttendanceStatus.Present),
				marks.Count(mark => mark.Status == AttendanceStatus.Absent && !mark.OnApprovedLeave),
				marks.Count(mark => mark.OnApprovedLeave));
			if (includeAdminCoverage)
			{
				var marked = summary.StudentAttendance.Present + summary.StudentAttendance.Absent + summary.StudentAttendance.OnApprovedLeave;
				summary.StudentAttendance = summary.StudentAttendance with { ExpectedStudents = expectedStudents.Count,
					MarkedStudents = marked, NotMarkedStudents = expectedStudents.Count - marked };
			}
		}
		return (summary, registers);
	}
}
