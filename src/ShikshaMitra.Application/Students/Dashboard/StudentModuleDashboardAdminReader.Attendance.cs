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
			result.AttendanceToday = (await EvaluateRegistersAsync(filter, date, includeStudentMarks: context.Mode == "principal")).Summary;
		if (context.Links.Any(l => l.Id == "leave"))
		{
			var count = await LazyServiceProvider.LazyGetRequiredService<StudentLeaveAppService>().GetStatusCountsAsync(new GetStudentLeaveListInput {
				AcademicYearId = filter.YearId, BoardId = filter.BoardId, EducationMediumId = filter.MediumId, StandardId = filter.StandardId, DivisionId = filter.DivisionId });
			var metric = Metric("leave", "Pending leave requests", checked((int)count.PendingCount), filter.Link("/student/attendance/leave-absent", "pending"), P.Attendance_LeaveAndAbsent.View, "warning");
			result.WorkGroups.Add(metric); result.Metrics.Add(metric);
		}
	}

	public async Task<PagedResultDto<StudentModuleDashboardRegisterDto>> RegistersAsync(
		StudentModuleDashboardFilter filter, int skipCount, int maxResultCount, string? status, DateOnly? date, bool principal = false)
	{
		if (skipCount < 0 || maxResultCount is < 1 or > 100 || status is not (null or "missing") && !(principal && status == "all"))
			throw new BusinessException("Students:Records:InvalidDirectoryQuery");
		var evaluated = await EvaluateRegistersAsync(filter, date);
		var matching = evaluated.Registers.Where(r => status switch
			{
				"all" => true,
				"missing" => r.Status == "missing",
				_ => r.Status != "submitted"
			})
			.OrderBy(r => r.Status == "review" ? 0 : r.Status == "missing" ? 1 : 2)
			.ThenBy(r => r.ClassName).ThenBy(r => r.DivisionName).ThenBy(r => r.DivisionId).ToList();
		var page = matching.Skip(skipCount).Take(maxResultCount).ToList();
		if (principal && page.Count > 0)
		{
			var access = LazyServiceProvider.LazyGetRequiredService<AttendanceWorkspaceAccessService>();
			if (!await access.IsAdminAsync())
			{
				var assigned = (await access.AssignedClassesAsync(filter.YearId)).Select(item => (item.StandardId, item.DivisionId)).ToHashSet();
				foreach (var register in page.Where(row => !assigned.Contains((row.StandardId, row.DivisionId))))
					register.Href = "";
			}
		}
		return new(matching.Count, page);
	}

	private async Task<(StudentModuleDashboardAttendanceTodayDto Summary, List<StudentModuleDashboardRegisterDto> Registers)> EvaluateRegistersAsync(
		StudentModuleDashboardFilter filter, DateOnly? requestedDate, bool includeStudentMarks = false)
	{
		const string attendancePath = "/student/attendance/take-attendance";
		var now = Clock.Now;
		var policy = await LazyServiceProvider.LazyGetRequiredService<AttendancePolicyResolver>().ResolveAsync(filter.YearId, now.Date);
		var today = DateOnly.FromDateTime(AttendanceSchoolDate.Today(policy.Options, now));
		var schoolDate = requestedDate ?? today;
		if (schoolDate > today)
			throw new AbpValidationException("Choose today or an earlier attendance date.",
				[new ValidationResult("Choose today or an earlier attendance date.", ["date"])]);

		var date = schoolDate.ToDateTime(TimeOnly.MinValue);
		var datePath = $"{attendancePath}?date={schoolDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}";
		var summary = new StudentModuleDashboardAttendanceTodayDto { SchoolDate = date, SchoolToday = today, TimeZone = policy.Options.SchoolTimeZone,
			Href = filter.Link(includeStudentMarks ? datePath + "&status=all" : datePath, "pending-registers"),
			MissingHref = filter.Link(datePath + "&status=missing", "pending-registers") };
		var year = await LazyServiceProvider.LazyGetRequiredService<IRepository<AcademicYear, Guid>>().GetAsync(y => y.Id == filter.YearId && y.TenantId == CurrentTenant.Id);
		var registers = new List<StudentModuleDashboardRegisterDto>();
		if (date < year.StartDate.Date || date > year.EndDate.Date) { summary.Availability = "outsideYear"; return (summary, registers); }
		var hierarchy = await options.GetAsync(filter.YearId);
		var mediumIds = hierarchy.Mediums.Where(m => !filter.BoardId.HasValue || m.ParentId == filter.BoardId).Select(m => m.Id).ToHashSet();
		var standards = hierarchy.Standards.Where(s => mediumIds.Contains(s.ParentId!.Value) && (!filter.MediumId.HasValue || s.ParentId == filter.MediumId) &&
			(!filter.StandardId.HasValue || s.Id == filter.StandardId)).ToDictionary(s => s.Id);
		var divisions = hierarchy.Divisions.Where(d => d.ParentId.HasValue && standards.ContainsKey(d.ParentId.Value) && (!filter.DivisionId.HasValue || d.Id == filter.DivisionId));
		var divisionList = divisions.ToDictionary(d => d.Id);
		var states = await LazyServiceProvider.LazyGetRequiredService<AttendanceDailyRegisterProjection>().ReadAsync(filter.YearId,
			divisionList.Values.Select(d => (d.ParentId!.Value, d.Id)).ToArray(), date, includeStudentMarks);
		foreach (var state in states)
		{
			summary.Provisional |= state.Provisional;
			if (state.ExpectedStudents == 0) continue;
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
			var marks = states.Where(state => state.ExpectedStudents > 0).SelectMany(state => state.StudentMarks).Distinct()
				.GroupBy(mark => mark.StudentId).Where(group => group.Count() == 1).Select(group => group.Single()).ToList();
			summary.StudentAttendance = new(marks.Count(mark => mark.Status == AttendanceStatus.Present),
				marks.Count(mark => mark.Status == AttendanceStatus.Absent && !mark.OnApprovedLeave),
				marks.Count(mark => mark.OnApprovedLeave));
		}
		return (summary, registers);
	}
}
