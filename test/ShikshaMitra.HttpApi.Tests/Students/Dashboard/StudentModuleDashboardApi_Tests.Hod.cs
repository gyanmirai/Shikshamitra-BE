using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Academic.Calendar;
using ShikshaMitra.Academic.Curriculum;
using ShikshaMitra.Academic.Curriculum.Settings;
using ShikshaMitra.Academic.HomeworkAssignment;
using ShikshaMitra.Academic.Syllabus;
using ShikshaMitra.Common;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Students.Attendance;
using ShikshaMitra.Students.StudentEnrollments;
using ShikshaMitra.TenantSettings.AcademicYears;
using Shouldly;
using Volo.Abp.Data;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.Security.Claims;
using Xunit;
using A = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Academics;
using P = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Students;

namespace ShikshaMitra.Students.Dashboard;

public partial class StudentModuleDashboardApi_Tests
{
	[Fact]
	public async Task Hod_dashboard_uses_reporting_relationship_and_exact_filtered_allocations()
	{
		var hodId = await SeedUserAsync();
		var adminId = await SeedAdminAsync();
		var reportingTeacherId = await SeedUserAsync();
		var indirectTeacherId = await SeedUserAsync();
		var unrelatedTeacherId = await SeedUserAsync();
		var tenant = Guid.Parse(TestAuthHandler.TestTenantId);
		var date = DateTime.SpecifyKind(DateTime.UtcNow.Date.AddDays(-2), DateTimeKind.Unspecified);
		DashboardAcademicPath path = null!;
		Guid inside = default, secondInside = default, scopedOut = default, english = default, science = default, differentTeam = default, teacherEmployeeId = default;
		Guid indirectEmployeeId = default, delayedChapterId = default, pendingHomeworkId = default;
		await WithTenantAsync(async services =>
		{
			using var identity = services.GetRequiredService<ICurrentPrincipalAccessor>().Change(new ClaimsPrincipal(new ClaimsIdentity([
				new Claim(AbpClaimTypes.UserId, adminId.ToString()), new Claim(AbpClaimTypes.Role, "Admin")], "Test")));
			path = await CreateDashboardAcademicPathAsync(services, date);
			inside = (await CreateDashboardDivisionAsync(services, path.StandardId, "HOD A")).Id;
			secondInside = (await CreateDashboardDivisionAsync(services, path.StandardId, "HOD B")).Id;
			scopedOut = (await CreateDashboardDivisionAsync(services, path.StandardId, "HOD C")).Id;
			var roles = services.GetRequiredService<IdentityRoleManager>();
			if (!await roles.RoleExistsAsync("HOD"))
				(await roles.CreateAsync(new IdentityRole(Guid.NewGuid(), "HOD", tenant))).Succeeded.ShouldBeTrue();
			var users = services.GetRequiredService<IdentityUserManager>();
			(await users.AddToRoleAsync(await users.GetByIdAsync(hodId), "HOD")).Succeeded.ShouldBeTrue();
			var employeeRole = new IdentityRole(Guid.NewGuid(), $"DashboardReporting{Guid.NewGuid():N}", tenant);
			employeeRole.SetProperty(EmployeeRoleAudience.ExtraPropertyName, EmployeeRoleAudience.Employee);
			employeeRole.SetProperty(EmployeeOnboardingRoleAssignment.ExtraPropertyName, true);
			await services.GetRequiredService<IRepository<IdentityRole, Guid>>().InsertAsync(employeeRole, true);
			var hod = await AddDashboardReportingEmployeeAsync(services, hodId, employeeRole.Id, "Science");
			var teacher = await AddDashboardReportingEmployeeAsync(services, reportingTeacherId, employeeRole.Id, "Languages", hod.Id);
			teacherEmployeeId = teacher.Id;
			var indirect = await AddDashboardReportingEmployeeAsync(services, indirectTeacherId, employeeRole.Id, "Mathematics", teacher.Id);
			indirectEmployeeId = indirect.Id;
			var unrelated = await AddDashboardReportingEmployeeAsync(services, unrelatedTeacherId, employeeRole.Id, "Science");
			await services.GetRequiredService<IRepository<UserScopeAssignment, Guid>>().InsertAsync(new UserScopeAssignment(Guid.NewGuid(),
				tenant, userId: hodId, academicYearId: path.YearId, educationBoardId: path.BoardId, educationMediumId: path.MediumId,
				educationMediumStageId: path.StageId, standardId: path.StandardId, divisionId: inside), true);
			await services.GetRequiredService<IRepository<UserScopeAssignment, Guid>>().InsertAsync(new UserScopeAssignment(Guid.NewGuid(),
				tenant, userId: hodId, academicYearId: path.YearId, educationBoardId: path.BoardId, educationMediumId: path.MediumId,
				educationMediumStageId: path.StageId, standardId: path.StandardId, divisionId: secondInside), true);
			english = await AddDashboardSubjectAllocationAsync(services, path, tenant, "English", teacher.Id, SubjectStatus.Published, inside, scopedOut);
			science = await AddDashboardSubjectAllocationAsync(services, path, tenant, "Science", teacher.Id, SubjectStatus.Published);
			// A teacher allocated both class-wide and by division is counted once. The unrelated co-teacher is withheld.
			var scienceAllocation = new TeacherSubjectAllocation(Guid.NewGuid(), path.StandardId, inside, science);
			foreach (var id in new[] { teacher.Id, indirect.Id, unrelated.Id })
				scienceAllocation.Teachers.Add(new AllocatedTeacher(scienceAllocation.Id, id));
			await services.GetRequiredService<IRepository<TeacherSubjectAllocation, Guid>>().InsertAsync(scienceAllocation, true);
			differentTeam = await AddDashboardSubjectAllocationAsync(services, path, tenant, "Chemistry", unrelated.Id, SubjectStatus.Published, inside);
			await AddDashboardSubjectAllocationAsync(services, path, tenant, "Archived science", teacher.Id, SubjectStatus.Archived, inside);
			var studentCase = await SeedCaseAsync(services, hodId, inside, path);
			var enrollments = services.GetRequiredService<IRepository<StudentEnrollment, Guid>>();
			var enrollment = await enrollments.GetAsync(studentCase.StudentEnrollmentId!.Value);
			enrollment.ConfirmAttendanceStart(date.AddDays(-1));
			await enrollments.UpdateAsync(enrollment, true);
			var secondCase = await SeedCaseAsync(services, hodId, secondInside, path);
			var secondEnrollment = await enrollments.GetAsync(secondCase.StudentEnrollmentId!.Value);
			secondEnrollment.ConfirmAttendanceStart(date.AddDays(-1));
			await enrollments.UpdateAsync(secondEnrollment, true);
			var assigned = await services.GetRequiredService<IRepository<AssignedSubject, Guid>>().GetAsync(row => row.SubjectId == science);
			var plannedStart = new DateTimeOffset(date.AddDays(-5), TimeSpan.Zero);
			var plannedEnd = new DateTimeOffset(date.AddDays(-1), TimeSpan.Zero);
			var chapters = services.GetRequiredService<IRepository<AssignedSubjectChapter, Guid>>();
			var delayed = await chapters.InsertAsync(new AssignedSubjectChapter(Guid.NewGuid(), assigned.Id, 1, "Delayed chapter",
				plannedStart, plannedEnd) { TenantId = tenant, AssignedSubjectId = assigned.Id }, true);
			delayedChapterId = delayed.Id;
			var completed = await chapters.InsertAsync(new AssignedSubjectChapter(Guid.NewGuid(), assigned.Id, 2, "Completed chapter",
				plannedStart, plannedEnd) { TenantId = tenant, AssignedSubjectId = assigned.Id }, true);
			var chapterProgress = new ChapterProgress(Guid.NewGuid(), completed.Id, inside);
			chapterProgress.UpdateProgress(100);
			await services.GetRequiredService<IRepository<ChapterProgress, Guid>>().InsertAsync(chapterProgress, true);
			var type = await services.GetRequiredService<HomeworkTypeManager>().CreateAsync(path.MediumId, "HOD homework");
			var pendingHomework = new HomeworkAssignmentEntity(Guid.NewGuid(), path.StandardId, science, "Pending evaluation", "Fixture",
				type.Id, SubmissionType.OnlineText, tenant, path.YearId, educationBoardId: path.BoardId,
				educationMediumId: path.MediumId, educationMediumStageId: path.StageId) { DivisionId = inside };
			pendingHomework.ChangeStatus(HomeworkStatus.Published);
			await services.GetRequiredService<IRepository<HomeworkAssignmentEntity, Guid>>().InsertAsync(pendingHomework, true);
			pendingHomeworkId = pendingHomework.Id;
			var pendingSubmission = new StudentSubmissionEntity(Guid.NewGuid(), pendingHomework.Id, enrollment.StudentId, inside,
				DateTime.UtcNow.AddDays(-1), tenant);
			pendingSubmission.UpdateStatus(SubmissionStatus.Submitted);
			await services.GetRequiredService<IStudentSubmissionRepository>().InsertAsync(pendingSubmission, true);
			var year = await services.GetRequiredService<IRepository<AcademicYear, Guid>>().GetAsync(path.YearId);
			var calendar = new AcademicCalendar(Guid.NewGuid(), tenant, path.MediumId, path.YearId, "HOD dashboard", year.StartDate, year.EndDate, isDefault: true);
			calendar.Publish(hodId);
			await services.GetRequiredService<IRepository<AcademicCalendar, Guid>>().InsertAsync(calendar, true);
			await services.GetRequiredService<IRepository<AcademicCalendarDay, Guid>>().InsertAsync(
				new AcademicCalendarDay(Guid.NewGuid(), tenant, calendar.Id, date, DayType.WorkingDay, "School day"), true);
			await services.GetRequiredService<IRepository<AcademicCalendarDay, Guid>>().InsertAsync(
				new AcademicCalendarDay(Guid.NewGuid(), tenant, calendar.Id, date.AddDays(-1), DayType.WorkingDay, "Submitted day"), true);
			await services.GetRequiredService<IRepository<AcademicCalendarDay, Guid>>().InsertAsync(
				new AcademicCalendarDay(Guid.NewGuid(), tenant, calendar.Id, date.AddDays(1), DayType.Holiday, "Holiday"), true);
			var manager = services.GetRequiredService<AttendanceManager>();
			var recordedDate = date.AddDays(-1);
			var policy = await services.GetRequiredService<AttendancePolicyResolver>().ResolveAsync(path.YearId, recordedDate);
			var policyJson = JsonSerializer.Serialize(policy.Options);
			var day = await manager.GetOrCreateAttendanceDayAsync(path.YearId, path.StandardId, inside, recordedDate);
			await manager.MarkAttendanceAsync(day.Id, [new() { StudentId = enrollment.StudentId, EnrollmentId = enrollment.Id,
				Date = recordedDate, Status = AttendanceStatus.Present, PolicyJson = policyJson, PresentCredit = 1 }]);
			day.SaveRevision(Guid.NewGuid(), "submit", true, "HOD coverage fixture", policyJson);
			await services.GetRequiredService<IAttendanceDayRepository>().UpdateAsync(day, true);
		});
		var url = $"{Root}/hod?academicYearId={path.YearId}&date={date:yyyy-MM-dd}";
		using var hodClient = Permissions(P.Dashboard.View, P.Attendance_MarkAttendance.View, ShikshaMitraSubModulePermissions.Attendance,
			ShikshaMitraSubmodulePermissions.ClassManagement.ChaptersProgress.View, ShikshaMitraSubModulePermissions.Chapters,
			ShikshaMitraModulePermissions.ClassManagement, A.HomeworkAndAssignment_AssessmentAndFeedback.View,
			A.HomeworkAndAssignment_LearningTasks.View, ShikshaMitraSubModulePermissions.HomeworkAssignment, ShikshaMitraModulePermissions.Academics);
		hodClient.DefaultRequestHeaders.Add(TestAuthHandler.TestUserIdHeader, hodId.ToString());
		(await ReadContextAsync(hodClient)).Mode.ShouldBe("hod");
		var all = await ReadHodDashboardAsync(hodClient, url);
		all.DepartmentName.ShouldBe("Science");
		all.Options.Select(row => (row.SubjectId, row.DivisionId)).ShouldBe([(english, inside), (science, inside), (science, secondInside)], ignoreOrder: true);
		all.Rows.Select(row => (row.SubjectId, row.DivisionId)).ShouldBe([(english, inside), (science, inside), (science, secondInside)], ignoreOrder: true);
		all.ReportingTeachers.Select(row => row.Id).OrderBy(id => id).ShouldBe(new[] { teacherEmployeeId, indirectEmployeeId }.OrderBy(id => id));
		all.ReportingTeachers.Select(row => row.Id).OrderBy(id => id)
			.ShouldBe(all.Rows.SelectMany(row => row.Teachers).Select(teacher => teacher.Id).Distinct().OrderBy(id => id));
		all.AttendanceTrend.ShouldBeEmpty();
		all.Rows.Single(row => row.SubjectId == english).Teachers.Single().Id.ShouldBe(teacherEmployeeId);
		var scienceRow = all.Rows.Single(row => row.SubjectId == science && row.DivisionId == inside);
		scienceRow.Teachers.Count.ShouldBe(2);
		all.Rows.Single(row => row.DivisionId == secondInside).Teachers.Single().Id.ShouldBe(teacherEmployeeId);
		scienceRow.TotalChapters.ShouldBe(2);
		scienceRow.CompletedChapters.ShouldBe(1);
		scienceRow.BehindChapters.ShouldBe(1);
		scienceRow.BehindChapterItems!.Single().Id.ShouldBe(delayedChapterId);
		scienceRow.BehindChapterItems!.Single().Title.ShouldBe("Delayed chapter");
		scienceRow.PendingTasks!.Single().Id.ShouldBe(pendingHomeworkId);
		scienceRow.PendingEvaluations.ShouldBe(1);
		scienceRow.PendingTasks!.Sum(task => task.PendingCount).ShouldBe(scienceRow.PendingEvaluations!.Value);
		all.Rows.Sum(row => row.BehindChapters).ShouldBe(3);
		all.Rows.Sum(row => row.BehindChapterItems!.Count).ShouldBe(3);
		all.Rows.Sum(row => row.PendingEvaluations).ShouldBe(1);
		all.Rows.SelectMany(row => row.PendingTasks!).Sum(task => task.PendingCount).ShouldBe(1);
		all.Registers.Select(row => row.DivisionId).ShouldBe([inside, secondInside], ignoreOrder: true);
		all.Registers.ShouldAllBe(row => row.Status == "missing" && row.Href == null);

		var filtered = await ReadHodDashboardAsync(hodClient, $"{url}&subjectId={english}&standardId={path.StandardId}&divisionId={inside}");
		filtered.Rows.Single().SubjectId.ShouldBe(english);
		filtered.ReportingTeachers.Single().Id.ShouldBe(teacherEmployeeId);
		filtered.Rows.Single().Teachers.Single().Id.ShouldBe(teacherEmployeeId);
		filtered.Rows.Single().BehindChapterItems!.ShouldBeEmpty();
		filtered.Rows.Single().PendingEvaluations.ShouldBe(0);
		filtered.Registers.Single().ShouldBe(all.Registers.Single(row => row.DivisionId == inside));
		var outside = await ReadHodDashboardAsync(hodClient, $"{url}&divisionId={scopedOut}");
		outside.Rows.ShouldBeEmpty();
		outside.Registers.ShouldBeEmpty();
		outside.ReportingTeachers.ShouldBeEmpty();
		var otherTeam = await ReadHodDashboardAsync(hodClient, $"{url}&subjectId={differentTeam}");
		otherTeam.Rows.ShouldBeEmpty();
		otherTeam.ReportingTeachers.ShouldBeEmpty();
		var trendUrl = $"{url}&from={date.AddDays(-2):yyyy-MM-dd}&to={date.AddDays(1):yyyy-MM-dd}";
		var trend = await ReadHodDashboardAsync(hodClient, trendUrl);
		trend.AttendanceTrend.ShouldBe([
			new(DateOnly.FromDateTime(date.AddDays(-2)), null, null),
			new(DateOnly.FromDateTime(date.AddDays(-1)), 2, 1),
			new(DateOnly.FromDateTime(date), 2, 0),
			new(DateOnly.FromDateTime(date.AddDays(1)), 0, 0)]);
		(await ReadHodDashboardAsync(hodClient, $"{trendUrl}&subjectId={science}")).AttendanceTrend.ShouldBe(trend.AttendanceTrend);
		var focusedTrend = await ReadHodDashboardAsync(hodClient, $"{trendUrl}&subjectId={english}");
		focusedTrend.AttendanceTrend.ShouldBe([
			new(DateOnly.FromDateTime(date.AddDays(-2)), null, null),
			new(DateOnly.FromDateTime(date.AddDays(-1)), 1, 1),
			new(DateOnly.FromDateTime(date), 1, 0),
			new(DateOnly.FromDateTime(date.AddDays(1)), 0, 0)]);
		(await ReadHodDashboardAsync(hodClient, $"{trendUrl}&subjectId={science}&divisionId={inside}")).AttendanceTrend.ShouldBe(focusedTrend.AttendanceTrend);
		(await ReadHodDashboardAsync(hodClient, $"{trendUrl}&divisionId={scopedOut}")).AttendanceTrend.ShouldBeEmpty();
		using (var invalid = await hodClient.GetAsync($"{url}&from={date:yyyy-MM-dd}")) invalid.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		using (var invalid = await hodClient.GetAsync($"{url}&from={date.AddDays(-30):yyyy-MM-dd}&to={date.AddDays(1):yyyy-MM-dd}"))
			invalid.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

		using var dashboardOnly = Permissions(P.Dashboard.View);
		dashboardOnly.DefaultRequestHeaders.Add(TestAuthHandler.TestUserIdHeader, hodId.ToString());
		var limited = await ReadHodDashboardAsync(dashboardOnly, trendUrl);
		limited.CanViewAttendance.ShouldBeFalse();
		limited.Registers.ShouldBeEmpty();
		limited.AttendanceTrend.ShouldBeEmpty();
		limited.Rows.ShouldAllBe(row => row.PendingEvaluations == null && row.CompletedChapters == null && row.BehindChapterItems == null);
		using var unassignedRole = Permissions(P.Dashboard.View);
		unassignedRole.DefaultRequestHeaders.Add(TestAuthHandler.TestUserIdHeader, reportingTeacherId.ToString());
		using var denied = await unassignedRole.GetAsync(url);
		denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden);

		await WithTenantAsync(async services =>
		{
			var users = services.GetRequiredService<IdentityUserManager>();
			var teacher = await users.GetByIdAsync(reportingTeacherId);
			teacher.SetIsActive(false);
			(await users.UpdateAsync(teacher)).Succeeded.ShouldBeTrue();
		});
		(await ReadHodDashboardAsync(hodClient, url)).Rows.Select(row => (row.SubjectId, row.DivisionId))
			.ShouldBe([(english, inside), (science, inside), (science, secondInside)], ignoreOrder: true);

		await WithTenantAsync(async services =>
		{
			var repository = services.GetRequiredService<IRepository<Employee, Guid>>();
			var teacher = await repository.GetAsync(teacherEmployeeId);
			teacher.RemoveReportingManager();
			await repository.UpdateAsync(teacher, true);
		});
		var revoked = await ReadHodDashboardAsync(hodClient, trendUrl);
		revoked.Rows.ShouldBeEmpty();
		revoked.ReportingTeachers.ShouldBeEmpty();
		revoked.AttendanceTrend.ShouldBeEmpty();
	}

	private static async Task<StudentHodDashboardDto> ReadHodDashboardAsync(HttpClient client, string url)
	{
		using var response = await client.GetAsync(url);
		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
		return (await response.Content.ReadFromJsonAsync<StudentHodDashboardDto>(JsonOptions))!;
	}

	private static async Task<Employee> AddDashboardReportingEmployeeAsync(IServiceProvider services, Guid userId,
		Guid roleId, string department, Guid? managerId = null)
	{
		var identity = userId.ToByteArray();
		var pan = new string(identity.Take(5).Select(value => (char)('A' + value % 26)).ToArray()) +
			(BitConverter.ToUInt32(identity, 8) % 10000).ToString("D4") + "A";
		var aadhaar = "9" + (BitConverter.ToUInt64(identity, 0) % 100000000000).ToString("D11");
		var employee = await services.GetRequiredService<EmployeeManager>().CreateEmployeeAsync(userId, roleId,
			"Dashboard", "Employee", null, "Employee", EmployeeStatusType.Active, null,
			panNo: pan, adharNo: aadhaar, department: department, employeeGroup: EmployeeGroupType.Teaching);
		if (managerId.HasValue) employee.AssignReportingManager(managerId.Value);
		return await services.GetRequiredService<IRepository<Employee, Guid>>().InsertAsync(employee, true);
	}

	private static async Task<Guid> AddDashboardSubjectAllocationAsync(IServiceProvider services, DashboardAcademicPath path,
		Guid tenant, string name, Guid employeeId, SubjectStatus status, params Guid[] divisions)
	{
		var subject = new Subject(Guid.NewGuid(), tenant, name, "#123456", path.MediumId);
		await services.GetRequiredService<IRepository<Subject, Guid>>().InsertAsync(subject, true);
		var assignment = new AssignedSubject(Guid.NewGuid(), tenant, path.StandardId, subject.Id, name, status);
		if (divisions.Length == 0) assignment.SetPrimaryTeacher(employeeId);
		await services.GetRequiredService<IRepository<AssignedSubject, Guid>>().InsertAsync(assignment, true);
		var repo = services.GetRequiredService<IRepository<TeacherSubjectAllocation, Guid>>();
		foreach (var divisionId in divisions)
		{
			var allocation = new TeacherSubjectAllocation(Guid.NewGuid(), path.StandardId, divisionId, subject.Id);
			allocation.Teachers.Add(new AllocatedTeacher(allocation.Id, employeeId));
			await repo.InsertAsync(allocation, true);
		}
		return subject.Id;
	}
}
