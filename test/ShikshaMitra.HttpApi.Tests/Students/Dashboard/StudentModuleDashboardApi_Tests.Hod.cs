using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Academic.Calendar;
using ShikshaMitra.Academic.Curriculum;
using ShikshaMitra.Academic.Curriculum.Settings;
using ShikshaMitra.Common;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Students.StudentEnrollments;
using ShikshaMitra.TenantSettings.AcademicYears;
using Shouldly;
using Volo.Abp.Data;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Xunit;
using P = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Students;

namespace ShikshaMitra.Students.Dashboard;

public partial class StudentModuleDashboardApi_Tests
{
	[Fact]
	public async Task Hod_dashboard_uses_reporting_relationship_and_exact_filtered_allocations()
	{
		var hodId = await SeedUserAsync();
		var reportingTeacherId = await SeedUserAsync();
		var unrelatedTeacherId = await SeedUserAsync();
		var tenant = Guid.Parse(TestAuthHandler.TestTenantId);
		var date = DateTime.SpecifyKind(DateTime.UtcNow.Date.AddDays(-2), DateTimeKind.Unspecified);
		DashboardAcademicPath path = null!;
		Guid inside = default, scopedOut = default, english = default, science = default, differentTeam = default, teacherEmployeeId = default;
		await WithTenantAsync(async services =>
		{
			path = await CreateDashboardAcademicPathAsync(services, date);
			inside = (await CreateDashboardDivisionAsync(services, path.StandardId, "HOD A")).Id;
			scopedOut = (await CreateDashboardDivisionAsync(services, path.StandardId, "HOD B")).Id;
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
			var unrelated = await AddDashboardReportingEmployeeAsync(services, unrelatedTeacherId, employeeRole.Id, "Science");
			await services.GetRequiredService<IRepository<UserScopeAssignment, Guid>>().InsertAsync(new UserScopeAssignment(Guid.NewGuid(),
				tenant, userId: hodId, academicYearId: path.YearId, educationBoardId: path.BoardId, educationMediumId: path.MediumId,
				educationMediumStageId: path.StageId, standardId: path.StandardId, divisionId: inside), true);
			english = await AddDashboardSubjectAllocationAsync(services, path, tenant, "English", teacher.Id, SubjectStatus.Published, inside, scopedOut);
			science = await AddDashboardSubjectAllocationAsync(services, path, tenant, "Science", teacher.Id, SubjectStatus.Published);
			differentTeam = await AddDashboardSubjectAllocationAsync(services, path, tenant, "Chemistry", unrelated.Id, SubjectStatus.Published, inside);
			await AddDashboardSubjectAllocationAsync(services, path, tenant, "Archived science", teacher.Id, SubjectStatus.Archived, inside);
			var studentCase = await SeedCaseAsync(services, hodId, inside, path);
			var enrollments = services.GetRequiredService<IRepository<StudentEnrollment, Guid>>();
			var enrollment = await enrollments.GetAsync(studentCase.StudentEnrollmentId!.Value);
			enrollment.ConfirmAttendanceStart(date);
			await enrollments.UpdateAsync(enrollment, true);
			var year = await services.GetRequiredService<IRepository<AcademicYear, Guid>>().GetAsync(path.YearId);
			var calendar = new AcademicCalendar(Guid.NewGuid(), tenant, path.MediumId, path.YearId, "HOD dashboard", year.StartDate, year.EndDate, isDefault: true);
			calendar.Publish(hodId);
			await services.GetRequiredService<IRepository<AcademicCalendar, Guid>>().InsertAsync(calendar, true);
			await services.GetRequiredService<IRepository<AcademicCalendarDay, Guid>>().InsertAsync(
				new AcademicCalendarDay(Guid.NewGuid(), tenant, calendar.Id, date, DayType.WorkingDay, "School day"), true);
		});
		var url = $"{Root}/hod?academicYearId={path.YearId}&date={date:yyyy-MM-dd}";
		using var hodClient = Permissions(P.Dashboard.View, P.Attendance_MarkAttendance.View, ShikshaMitraSubModulePermissions.Attendance);
		hodClient.DefaultRequestHeaders.Add(TestAuthHandler.TestUserIdHeader, hodId.ToString());
		(await ReadContextAsync(hodClient)).Mode.ShouldBe("hod");
		var all = await ReadHodDashboardAsync(hodClient, url);
		all.DepartmentName.ShouldBe("Science");
		all.Options.Select(row => row.SubjectId).ShouldBe([english, science]);
		all.Rows.Select(row => row.SubjectId).ShouldBe([english, science]);
		all.Registers.Single().DivisionId.ShouldBe(inside);
		all.Registers.Single().Status.ShouldBe("missing");
		all.Registers.Single().Href.ShouldBeNull();

		var filtered = await ReadHodDashboardAsync(hodClient, $"{url}&subjectId={english}&standardId={path.StandardId}&divisionId={inside}");
		filtered.Rows.Single().ShouldBe(all.Rows.First());
		filtered.Registers.Single().ShouldBe(all.Registers.Single());
		(await ReadHodDashboardAsync(hodClient, $"{url}&divisionId={scopedOut}")).Rows.ShouldBeEmpty();
		(await ReadHodDashboardAsync(hodClient, $"{url}&subjectId={differentTeam}")).Rows.ShouldBeEmpty();

		using var dashboardOnly = Permissions(P.Dashboard.View);
		dashboardOnly.DefaultRequestHeaders.Add(TestAuthHandler.TestUserIdHeader, hodId.ToString());
		var limited = await ReadHodDashboardAsync(dashboardOnly, url);
		limited.CanViewAttendance.ShouldBeFalse();
		limited.Registers.ShouldBeEmpty();
		limited.Rows.ShouldAllBe(row => row.PendingEvaluations == null && row.CompletedChapters == null);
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
		(await ReadHodDashboardAsync(hodClient, url)).Rows.Select(row => row.SubjectId).ShouldBe([english, science]);

		await WithTenantAsync(async services =>
		{
			var repository = services.GetRequiredService<IRepository<Employee, Guid>>();
			var teacher = await repository.GetAsync(teacherEmployeeId);
			teacher.RemoveReportingManager();
			await repository.UpdateAsync(teacher, true);
		});
		(await ReadHodDashboardAsync(hodClient, url)).Rows.ShouldBeEmpty();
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
