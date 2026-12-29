using System;
using System.Linq;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Academic.Calendar;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Students.Attendance;
using ShikshaMitra.Students.Attendance.Settings;
using ShikshaMitra.Students.StudentEnrollments;
using ShikshaMitra.TenantSettings.AcademicYears;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Security.Claims;
using Xunit;

namespace ShikshaMitra.Students.Dashboard;

public partial class StudentModuleDashboardApi_Tests
{
	[Fact]
	public async Task Principal_attendance_counts_only_submitted_marks_and_separates_approved_leave()
	{
		var userId = await SeedAdminAsync();
		await WithTenantAsync(async services =>
		{
			using var identity = services.GetRequiredService<ICurrentPrincipalAccessor>().Change(new ClaimsPrincipal(new ClaimsIdentity([
				new Claim(AbpClaimTypes.UserId, userId.ToString()), new Claim(AbpClaimTypes.Role, "Admin")
			], "Test")));
			var tenant = Guid.Parse(TestAuthHandler.TestTenantId);
			var path = await CreateDashboardAcademicPathAsync(services, DateTime.UtcNow);
			var date = DateTime.SpecifyKind(DateTime.UtcNow.Date.AddDays(-2), DateTimeKind.Unspecified);
			var year = await services.GetRequiredService<IRepository<AcademicYear, Guid>>().GetAsync(path.YearId);
			var calendar = new AcademicCalendar(Guid.NewGuid(), tenant, path.MediumId, path.YearId, "Principal attendance", year.StartDate, year.EndDate, isDefault: true);
			calendar.Publish(userId);
			await services.GetRequiredService<IRepository<AcademicCalendar, Guid>>().InsertAsync(calendar, true);
			await services.GetRequiredService<IRepository<AcademicCalendarDay, Guid>>().InsertAsync(
				new AcademicCalendarDay(Guid.NewGuid(), tenant, calendar.Id, date, DayType.WorkingDay, "Regular day"), true);
			var submitted = await CreateDashboardDivisionAsync(services, path.StandardId, "Principal review");
			var draft = await CreateDashboardDivisionAsync(services, path.StandardId, "Principal draft");
			var complete = await CreateDashboardDivisionAsync(services, path.StandardId, "Principal submitted");
			var reader = services.GetRequiredService<StudentModuleDashboardAdminReader>();
			var manager = services.GetRequiredService<AttendanceManager>();
			var header = await manager.GetOrCreateAttendanceDayAsync(path.YearId, path.StandardId, submitted.Id, date);
			var draftHeader = await manager.GetOrCreateAttendanceDayAsync(path.YearId, path.StandardId, draft.Id, date);
			var completeHeader = await manager.GetOrCreateAttendanceDayAsync(path.YearId, path.StandardId, complete.Id, date);
			var policy = await services.GetRequiredService<AttendancePolicyResolver>().ResolveAsync(path.YearId, date);
			var policyJson = JsonSerializer.Serialize(policy.Options);
			var enrollments = services.GetRequiredService<IRepository<StudentEnrollment, Guid>>();

			async Task<AttendanceManager.AttendanceEntryInput> RecordAsync(Guid divisionId, AttendanceStatus status)
			{
				var item = await SeedCaseAsync(services, userId, divisionId, path);
				var enrollment = await enrollments.GetAsync(item.StudentEnrollmentId!.Value);
				enrollment.ConfirmAttendanceStart(date);
				await enrollments.UpdateAsync(enrollment, true);
				return new()
				{
					StudentId = enrollment.StudentId, EnrollmentId = enrollment.Id, Date = date, Status = status, PolicyJson = policyJson,
					PresentCredit = status switch { AttendanceStatus.Present => 1, AttendanceStatus.Absent => 0, _ => null }
				};
			}

			var absentWithLeave = await RecordAsync(submitted.Id, AttendanceStatus.Absent);
			var leaveType = await services.GetRequiredService<StudentLeaveTypeManager>().CreateAsync("Principal " + Guid.NewGuid().ToString("N")[..8], "#334455");
			await services.GetRequiredService<IStudentLeaveTypeRepository>().InsertAsync(leaveType, true);
			var student = await services.GetRequiredService<IStudentRepository>().GetAsync(absentWithLeave.StudentId);
			var today = DateTimeOffset.UtcNow;
			var leave = await services.GetRequiredService<StudentLeaveManager>().CreateAsync(student, leaveType.Id, false, today, today.AddDays(1), "Projection fixture", null, null, null);
			var schoolZone = TimeZoneInfo.FindSystemTimeZoneById(policy.Options.SchoolTimeZone);
			var schoolMidnight = new DateTimeOffset(date, schoolZone.GetUtcOffset(date));
			leave.UpdateLeaveRequest(leaveType.Id, false, schoolMidnight, schoolMidnight, "Historical projection fixture", null, null, null);
			leave.Approve();
			await services.GetRequiredService<IStudentLeaveRepository>().InsertAsync(leave, true);
			absentWithLeave.ApprovedLeaveId = leave.Id;
			absentWithLeave.ExcludedFromPercentage = policy.Options.ApprovedLeaveTreatment == "Exclude";
			if (absentWithLeave.ExcludedFromPercentage) absentWithLeave.DenominatorCredit = 0;
			await manager.MarkAttendanceAsync(header.Id, [
				await RecordAsync(submitted.Id, AttendanceStatus.Present), await RecordAsync(submitted.Id, AttendanceStatus.Absent),
				absentWithLeave, await RecordAsync(submitted.Id, AttendanceStatus.Pending)
			]);
			await manager.MarkAttendanceAsync(draftHeader.Id, [await RecordAsync(draft.Id, AttendanceStatus.Present)]);
			var days = services.GetRequiredService<IAttendanceDayRepository>();
			header.SaveRevision(Guid.NewGuid(), "submit", true, "prior-roster", policyJson);
			await days.UpdateAsync(header, true);

			var completeMark = await RecordAsync(complete.Id, AttendanceStatus.Absent);
			var roster = await services.GetRequiredService<AttendanceRosterService>().LoadAsync(path.YearId, path.StandardId, complete.Id, date);
			await manager.MarkAttendanceAsync(completeHeader.Id, [completeMark]);
			completeHeader.SaveRevision(Guid.NewGuid(), "submit", true, roster.Revision, JsonSerializer.Serialize(roster.Options));
			await days.UpdateAsync(completeHeader, true);

			async Task<StudentModuleDashboardAttendanceTodayDto> ReadAsync(string mode, Guid? divisionId = null)
			{
				var section = new StudentModuleDashboardSectionDto { Key = "attendance", AcademicYearId = path.YearId };
				await reader.FillAsync(section, new() { Mode = mode, Links = [new() { Id = "attendance" }] },
					new(path.YearId, path.BoardId, path.MediumId, path.StandardId, divisionId), DateOnly.FromDateTime(date));
				return section.AttendanceToday!;
			}

			var principal = await ReadAsync("principal");
			principal.Submitted.ShouldBe(2);
			principal.Review.ShouldBe(1);
			principal.Draft.ShouldBe(1);
			principal.Href.ShouldContain("status=all");
			var filter = new StudentModuleDashboardFilter(path.YearId, path.BoardId, path.MediumId, path.StandardId, null);
			var registers = await reader.RegistersAsync(filter, 0, 20, "all", DateOnly.FromDateTime(date), principal: true);
			registers.TotalCount.ShouldBe(principal.Expected!.Value);
			registers.Items.Single(row => row.DivisionId == complete.Id).Status.ShouldBe("submitted");
			await Should.ThrowAsync<BusinessException>(() => reader.RegistersAsync(filter, 0, 20, "all", DateOnly.FromDateTime(date)));
			var payload = JsonSerializer.SerializeToElement(principal, JsonOptions);
			payload.TryGetProperty("studentAttendance", out var totals).ShouldBeTrue();
			totals.GetProperty("present").GetInt32().ShouldBe(1);
			totals.GetProperty("absent").GetInt32().ShouldBe(2);
			totals.GetProperty("onApprovedLeave").GetInt32().ShouldBe(1);

			var draftOnly = JsonSerializer.SerializeToElement(await ReadAsync("principal", draft.Id), JsonOptions).GetProperty("studentAttendance");
			draftOnly.GetProperty("present").GetInt32().ShouldBe(0);
			draftOnly.GetProperty("absent").GetInt32().ShouldBe(0);
			draftOnly.GetProperty("onApprovedLeave").GetInt32().ShouldBe(0);
			var outOfScope = await ReadAsync("principal", Guid.NewGuid());
			outOfScope.Availability.ShouldBe("noExpected");
			outOfScope.StudentAttendance.ShouldBeNull();
			var admin = JsonSerializer.SerializeToElement(await ReadAsync("admin"), JsonOptions);
			admin.TryGetProperty("studentAttendance", out var adminTotals).ShouldBeTrue();
			adminTotals.GetProperty("present").GetInt32().ShouldBe(1);
			adminTotals.GetProperty("absent").GetInt32().ShouldBe(2);
			adminTotals.GetProperty("onApprovedLeave").GetInt32().ShouldBe(1);
			adminTotals.GetProperty("expectedStudents").GetInt32().ShouldBe(6);
			adminTotals.GetProperty("markedStudents").GetInt32().ShouldBe(4);
			adminTotals.GetProperty("notMarkedStudents").GetInt32().ShouldBe(2);
			admin.GetProperty("href").GetString()!.ShouldNotContain("status=");
		});
	}
}
