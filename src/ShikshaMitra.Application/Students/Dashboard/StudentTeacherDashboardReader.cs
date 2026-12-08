using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Students.Attendance;
using ShikshaMitra.Students.Records;
using ShikshaMitra.Students.StudentRecords;
using ShikshaMitra.TenantSettings.AcademicYears;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Validation;
using P = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Students;

namespace ShikshaMitra.Students.Dashboard;

[RemoteService(false)]
public class StudentTeacherDashboardReader(StudentTeacherDashboardScope classScope, IRepository<AcademicYear, Guid> years,
	AttendancePolicyResolver attendancePolicies, AttendanceDailyRegisterProjection attendance, StudentLeaveAppService leaves,
	StudentDirectoryQueryService directory, StudentRecordsEnrollmentScopeService enrollmentScope, IStudentRepository students,
	StudentRecordsPolicyResolver recordsPolicies, StudentRecordsAccessService recordsAccess) : ApplicationService
{
	private const string AttendancePath = "/student/attendance/take-attendance";
	private const string StudentsPath = "/student/records/directory?population=Active";
	private const string LeavePath = "/student/attendance/leave-absent";

	public async Task<StudentTeacherDashboardDto> ReadAsync(StudentModuleDashboardContextDto context, Guid yearId,
		Guid? divisionId, DateOnly? requestedDate, bool canViewBirthdays)
	{
		var now = Clock.Now;
		var policy = await attendancePolicies.ResolveAsync(yearId, now.Date);
		var today = DateOnly.FromDateTime(AttendanceSchoolDate.Today(policy.Options, now));
		var date = requestedDate ?? today;
		if (date > today)
			throw new AbpValidationException("Choose today or an earlier attendance date.",
				[new ValidationResult("Choose today or an earlier attendance date.", ["date"])]);
		var year = await years.GetAsync(item => item.Id == yearId && item.TenantId == CurrentTenant.Id);
		var insideYear = date >= DateOnly.FromDateTime(year.StartDate) && date <= DateOnly.FromDateTime(year.EndDate);
		var (classes, selected) = await classScope.ReadAsync(yearId, divisionId);
		bool Has(string id) => context.Links.Any(link => link.Id == id);
		var canViewStudents = Has("directory");
		var canViewLeave = Has("leave");
		foreach (var item in classes)
		{
			var filter = Filter(yearId, item);
			if (canViewStudents) item.StudentsHref = filter.Link(StudentsPath, "class-strength");
			// Leave placement is snapshotted. Its Board filter follows the student's current placement.
			if (canViewLeave) item.PendingLeaveHref = (filter with { BoardId = null }).Link(LeavePath, "pending");
		}
		var singleClass = selected.Count == 1 ? selected[0] : null;
		var result = new StudentTeacherDashboardDto {
			SchoolDate = date, SchoolToday = today, Classes = classes, Availability = insideYear ? "available" : "outsideYear",
			StudentsHref = singleClass?.StudentsHref, PendingLeaveHref = singleClass?.PendingLeaveHref,
			CanViewBirthdays = canViewBirthdays && !await MasksIdentityAsync(yearId), CanViewTrend = Has("attendance-reports")
		};
		if (canViewStudents) result.ActiveStudents = await CountStudentsAsync(yearId, selected);
		if (canViewLeave)
		{
			result.PendingLeaveCount = singleClass == null
				? await leaves.CountAssignedPendingAsync(yearId, selected.Select(item => item.DivisionId).ToArray())
				: (await leaves.GetStatusCountsAsync(new() { AcademicYearId = yearId,
					EducationMediumId = singleClass.MediumId, StandardId = singleClass.StandardId, DivisionId = singleClass.DivisionId })).PendingCount;
		}
		if (!Has("attendance")) return result;
		result.Registers = [];
		if (!insideYear) return result;
		await ReadRegistersAsync(result, yearId, date, selected, canViewStudents);
		return result;
	}

	private async Task<int> CountStudentsAsync(Guid yearId, List<StudentTeacherDashboardClassDto> selected)
	{
		if (selected.Count == 0) return 0;
		var request = new StudentDirectoryRequest { AcademicYearId = yearId, Population = "Active", ActiveEnrollmentOnly = true };
		if (selected.Count == 1)
		{
			var item = selected[0];
			request.BoardId = item.BoardId;
			request.MediumId = item.MediumId;
			request.StandardId = item.StandardId;
			request.DivisionId = item.DivisionId;
			return await AsyncExecuter.CountAsync(await directory.GetPopulationAsync(request));
		}
		var divisionIds = selected.Select(item => item.DivisionId).ToArray();
		var activeEnrollments = await directory.GetScopedActiveEnrollmentsAsync(request);
		var population = await directory.GetPopulationAsync(request);
		return await AsyncExecuter.CountAsync(population.Where(student => activeEnrollments.Any(enrollment =>
			enrollment.StudentId == student.Id && enrollment.DivisionId.HasValue && Enumerable.Contains(divisionIds, enrollment.DivisionId.Value))));
	}

	private async Task ReadRegistersAsync(StudentTeacherDashboardDto result, Guid yearId, DateOnly date,
		List<StudentTeacherDashboardClassDto> selected, bool canViewStudents)
	{
		var states = await attendance.ReadAsync(yearId, selected.Select(item => (item.StandardId, item.DivisionId)).ToArray(),
			date.ToDateTime(TimeOnly.MinValue), includeStudentMarks: true);
		var byDivision = states.ToDictionary(state => state.DivisionId);
		var canMark = await AuthorizationService.IsGrantedAsync(P.Attendance_MarkAttendance.Add);
		var links = new Dictionary<Guid, string>();
		var path = $"{AttendancePath}?date={date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}";
		foreach (var item in selected)
		{
			var state = byDivision[item.DivisionId];
			var submitted = state.Status is "submitted" or "review";
			var status = state.ExpectedStudents == 0 && !submitted ? "notScheduled" : state.Status;
			var href = status == "notScheduled" ? null : Filter(yearId, item).Link(path);
			if (href != null) links[item.DivisionId] = href;
			result.Registers!.Add(new() {
				BoardId = item.BoardId, MediumId = item.MediumId, StandardId = item.StandardId, DivisionId = item.DivisionId,
				BoardName = item.BoardName, MediumName = item.MediumName,
				ClassName = item.ClassName, DivisionName = item.DivisionName, Status = status, Href = href,
				CanMark = canMark && state.IsMarkable && status is ("missing" or "draft"),
				Present = submitted ? state.StudentMarks.Count(mark => mark.Status == AttendanceStatus.Present) : null,
				Absent = submitted ? state.StudentMarks.Count(mark => mark.Status == AttendanceStatus.Absent && !mark.OnApprovedLeave) : null,
				OnApprovedLeave = submitted ? state.StudentMarks.Count(mark => mark.OnApprovedLeave) : null
			});
			result.Provisional |= state.Provisional;
		}
		// A student in two dated registers is counted once. A conflict is left to the register review.
		var absent = states.SelectMany(state => state.StudentMarks.Select(mark => (state.DivisionId, Mark: mark)))
			.GroupBy(row => row.Mark.StudentId).Where(group => group.Select(row => row.Mark).Distinct().Count() == 1)
			.Select(group => group.First()).Where(row => row.Mark.Status == AttendanceStatus.Absent && !row.Mark.OnApprovedLeave)
			.ToDictionary(row => row.Mark.StudentId, row => row.DivisionId);
		result.AbsentCount = absent.Count;
		if (canViewStudents && (absent.Count == 0 || !await MasksIdentityAsync(yearId)))
			result.Absences = await ReadAbsencesAsync(absent, selected, links);
	}

	private async Task<bool> MasksIdentityAsync(Guid yearId) =>
		(await recordsPolicies.ResolveAsync(yearId)).Policy.IsMasked("Identity", await recordsAccess.GetDatabaseRoleNamesAsync());

	private async Task<List<StudentTeacherDashboardAbsenceDto>> ReadAbsencesAsync(Dictionary<Guid, Guid> absent,
		List<StudentTeacherDashboardClassDto> selected, Dictionary<Guid, string> links)
	{
		if (absent.Count == 0) return [];
		var ids = absent.Keys.ToArray();
		var scoped = await enrollmentScope.ApplyStudentScopeAsync(await students.GetQueryableWithoutAutoIncludesAsync());
		var candidates = scoped.Where(student => Enumerable.Contains(ids, student.Id));
		var years = await AsyncExecuter.ToListAsync(candidates.Select(student => student.AcademicYearId).Distinct());
		var roles = await recordsAccess.GetDatabaseRoleNamesAsync();
		var visibleYears = new List<Guid>();
		foreach (var year in years.OfType<Guid>())
			if (!(await recordsPolicies.ResolveAsync(year)).Policy.IsMasked("Identity", roles)) visibleYears.Add(year);
		var visibleIds = visibleYears.ToArray();
		var showNullYear = years.Contains(null) && !(await recordsPolicies.ResolveAsync(null)).Policy.IsMasked("Identity", roles);
		var named = await AsyncExecuter.ToListAsync(candidates.Where(student => student.AcademicYearId.HasValue
			? Enumerable.Contains(visibleIds, student.AcademicYearId.Value) : showNullYear)
			.OrderBy(student => student.FirstName).ThenBy(student => student.LastName).ThenBy(student => student.Id).Take(50)
			.Select(student => new { student.Id, student.FirstName, student.MiddleName, student.LastName }));
		var classes = selected.ToDictionary(item => item.DivisionId);
		return named.Select(student => {
			var item = classes[absent[student.Id]];
			return new StudentTeacherDashboardAbsenceDto(student.Id,
				string.Join(' ', new[] { student.FirstName, student.MiddleName, student.LastName }.Where(name => !string.IsNullOrWhiteSpace(name))),
				item.ClassName, item.DivisionName, links[item.DivisionId]);
		}).ToList();
	}

	private static StudentModuleDashboardFilter Filter(Guid yearId, StudentTeacherDashboardClassDto item) =>
		new(yearId, item.BoardId, item.MediumId, item.StandardId, item.DivisionId);
}
