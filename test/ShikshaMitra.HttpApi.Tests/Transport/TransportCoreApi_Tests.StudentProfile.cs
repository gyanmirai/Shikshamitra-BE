using System;
using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Common.Responses;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using ShikshaMitra.Students;
using ShikshaMitra.Students.Records;
using ShikshaMitra.TenantSettings.AcademicSetups;
using ShikshaMitra.TenantSettings.AcademicSetups.EducationBoards;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.EducationMediums;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.Transport;

public partial class TransportCoreApi_Tests
{
	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Student_transport_profile_requires_both_read_permissions_and_preserves_exact_student_states()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var studentId = Guid.NewGuid();
		var firstName = UniqueName("Transport profile student");
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		Guid mediumId;
		Guid yearId;
		TransportStop stop;
		TransportRoute route;
		var requiredPermissions = new[] { ShikshaMitraSubmodulePermissions.Students.Records_StudentList.View,
			ShikshaMitraSubmodulePermissions.Transport.ApplicationManagement.View };
		using (var scope = Factory.Services.CreateScope())
		{
			var services = scope.ServiceProvider;
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
			using var unit = services.GetRequiredService<IUnitOfWorkManager>()
				.Begin(new AbpUnitOfWorkOptions { IsTransactional = true }, requiresNew: true);
			var year = await services.GetRequiredService<AcademicYearManager>().CreateAsync(UniqueName("Transport profile year"),
				DateTime.UtcNow.Date.AddDays(-30), DateTime.UtcNow.Date.AddDays(30));
			await services.GetRequiredService<IRepository<AcademicYear, Guid>>().InsertAsync(year, true);
			yearId = year.Id;
			var board = await services.GetRequiredService<EducationBoardManager>().CreateAsync(yearId, EducationBoardType.CBSE);
			await services.GetRequiredService<IRepository<EducationBoard, Guid>>().InsertAsync(board, true);
			var medium = await services.GetRequiredService<EducationMediumManager>().CreateAsync(board.Id, "English");
			await services.GetRequiredService<IRepository<EducationMedium, Guid>>().InsertAsync(medium, true);
			mediumId = medium.Id;
			var stage = await services.GetRequiredService<EducationMediumStageManager>().CreateAsync(mediumId, "Transport profile stage");
			await services.GetRequiredService<IRepository<EducationMediumStage, Guid>>().InsertAsync(stage, true);
			var student = new Student(studentId, tenantId, firstName, null, "Student", yearId, board.Id, mediumId, stage.Id,
				status: StudentLifeCycleStatusEnum.Enrolled);
			await services.GetRequiredService<IStudentRepository>().InsertAsync(student, true);
			var eligibility = new StudentRecordLegacyOverride(Guid.NewGuid(), tenantId, studentId,
				Guid.Parse(TestAuthHandler.TestUserId), "Verified historical enrollment for the transport profile fixture", null);
			eligibility.Decide(Guid.NewGuid(), true, "Reviewed fixture", DateTime.UtcNow);
			await services.GetRequiredService<IRepository<StudentRecordLegacyOverride, Guid>>().InsertAsync(eligibility);
			stop = new TransportStop(Guid.NewGuid(), tenantId, mediumId, "Profile stop", "Profile stop", null,
				null, 5, null, null, null, null);
			stop.SetAcademicYear(yearId);
			await services.GetRequiredService<IRepository<TransportStop, Guid>>().InsertAsync(stop);
			route = new TransportRoute(Guid.NewGuid(), tenantId, mediumId, "Profile route", "Profile route", "Pickup", 5,
				null, null, "Profile stop", "School", null, null, null, null);
			route.SetAcademicYear(yearId);
			await services.GetRequiredService<IRepository<TransportRoute, Guid>>().InsertAsync(route);
			await unit.CompleteAsync();
		}
		var url = $"/api/transport/student-profile/{studentId}?academicYearId={yearId}";
		foreach (var onlyPermission in requiredPermissions)
		{
			using var denied = CreateClientAs(Guid.Parse(TestAuthHandler.TestUserId));
			denied.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, onlyPermission);
			using var forbidden = await denied.GetAsync(url);
			forbidden.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		}
		using var restricted = CreateClientAs(Guid.Parse(TestAuthHandler.TestUserId));
		restricted.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, string.Join(",", requiredPermissions));
		var empty = (await restricted.GetFromJsonAsync<Result<TransportStudentProfileDto>>(url, JsonOptions))!.Data!;
		empty.StudentId.ShouldBe(studentId);
		empty.AcademicYearId.ShouldBe(yearId);
		empty.Assignment.ShouldBeNull();
		empty.Request.ShouldBeNull();
		empty.Journeys.ShouldBeEmpty();
		empty.History.Attendance.ShouldBeEmpty();
		empty.CanViewFinance.ShouldBeFalse();
		empty.CanViewAttendance.ShouldBeFalse();
		using (var wrongYear = await restricted.GetAsync($"/api/transport/student-profile/{studentId}?academicYearId={Factory.SeededAcademicYearId}"))
			wrongYear.StatusCode.ShouldBe(HttpStatusCode.Forbidden);

		var applicationId = Guid.NewGuid();
		using (var scope = Factory.Services.CreateScope())
		{
			var services = scope.ServiceProvider;
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
			using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			var request = new TransportApplication(applicationId, tenantId, mediumId, TransportApplicationType.NewEnrollment,
				TransportMemberType.Student, null, studentId, null, stop.Id, "Pickup", null, null, null, null, firstName,
				null, null, null, null, null, null);
			request.SetAcademicYear(yearId);
			request.SetRequestPreferences(route.Id, stop.Id, null, empty.AsOfDate, null, null, null, 800);
			await services.GetRequiredService<IRepository<TransportApplication, Guid>>().InsertAsync(request);
			await unit.CompleteAsync();
		}
		var pending = (await restricted.GetFromJsonAsync<Result<TransportStudentProfileDto>>(url, JsonOptions))!.Data!;
		pending.Assignment.ShouldBeNull();
		pending.Request!.Id.ShouldBe(applicationId);
		pending.Request.Status.ShouldBe("Pending");
		pending.Request.PickupStopName.ShouldBe(stop.StopName);
		pending.Request.Estimate.ShouldBeNull();
		pending.Fee.ShouldBeNull();
		pending.History.Requests.Length.ShouldBe(1);
		using var financeReader = CreateClientAs(Guid.Parse(TestAuthHandler.TestUserId));
		financeReader.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
			string.Join(",", requiredPermissions) + "," + ShikshaMitraSubmodulePermissions.Finance.Fees_StructureAssign.View);
		var estimate = (await financeReader.GetFromJsonAsync<Result<TransportStudentProfileDto>>(url, JsonOptions))!.Data!;
		estimate.Request!.Estimate!.Amount.ShouldBe(800m);
		using (var scope = Factory.Services.CreateScope())
		{
			var services = scope.ServiceProvider;
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
			using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			var repository = services.GetRequiredService<IRepository<TransportApplication, Guid>>();
			var application = await repository.GetAsync(applicationId);
			application.ChangeStatus(TransportApplicationStatus.Hold, Guid.Parse(TestAuthHandler.TestUserId), "Review required");
			await repository.UpdateAsync(application);
			await unit.CompleteAsync();
		}
		var onHold = (await restricted.GetFromJsonAsync<Result<TransportStudentProfileDto>>(url, JsonOptions))!.Data!;
		onHold.Assignment.ShouldBeNull();
		onHold.Request!.Id.ShouldBe(applicationId);
		onHold.Request.Status.ShouldBe("Hold");
		onHold.History.Requests[0].Status.ShouldBe("Hold");

		var assignmentId = Guid.NewGuid();
		var tripId = Guid.NewGuid();
		var runId = Guid.NewGuid();
		var markedAt = DateTimeOffset.UtcNow;
		using (var scope = Factory.Services.CreateScope())
		{
			var services = scope.ServiceProvider;
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
			using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			var effective = empty.AsOfDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
			var member = new TransportMember(Guid.NewGuid(), tenantId, mediumId, TransportMemberType.Student, studentId,
				null, firstName, null, null, null, null, null, null, null);
			member.SetAcademicYear(yearId);
			member.Activate(route.Id, stop.Id, effective, null);
			await services.GetRequiredService<IRepository<TransportMember, Guid>>().InsertAsync(member);
			var assignment = new TransportMemberRouteAssignment(assignmentId, tenantId, mediumId, member.Id, route.Id, stop.Id,
				applicationId, effective, 800m, null);
			assignment.SetAcademicYear(yearId);
			assignment.RecordServiceStops(stop.Id, null, null);
			await services.GetRequiredService<IRepository<TransportMemberRouteAssignment, Guid>>().InsertAsync(assignment);
			var applicationRepository = services.GetRequiredService<IRepository<TransportApplication, Guid>>();
			var request = await applicationRepository.GetAsync(applicationId);
			request.LinkMember(member.Id);
			request.RecordApproval(route.Id, stop.Id, null, 800m, empty.AsOfDate, assignment.Id, Guid.Parse(TestAuthHandler.TestUserId), null);
			await applicationRepository.UpdateAsync(request);
			var trip = new TransportScheduledTrip(tripId, tenantId, mediumId, route.Id, "Pickup timing", "Pickup",
				[(int)empty.AsOfDate.DayOfWeek], new TimeOnly(7, 0), new TimeOnly(8, 0), 20, null, null, null, false);
			trip.SetAcademicYear(yearId);
			trip.Publish(DateTime.UtcNow);
			await services.GetRequiredService<IRepository<TransportScheduledTrip, Guid>>().InsertAsync(trip);
			await services.GetRequiredService<IRepository<TransportScheduledTripStop, Guid>>().InsertAsync(
				new TransportScheduledTripStop(Guid.NewGuid(), tenantId, tripId, stop.Id, 1, new TimeOnly(7, 15), null));
			var run = new TransportAttendanceRun(runId, tenantId, yearId, trip, empty.AsOfDate, route.RouteName, null,
				[new(stop.Id, stop.StopName, new TimeOnly(7, 15), true), new(Guid.Empty, "School", new TimeOnly(8, 0), false)],
				[new(member.Id, firstName, null, null, stop.Id, Guid.Empty)], Guid.Parse(TestAuthHandler.TestUserId), markedAt);
			run.Mark(member.Id, stop.Id, TransportAttendanceActions.Board, null, Guid.Parse(TestAuthHandler.TestUserId), markedAt);
			run.Mark(member.Id, Guid.Empty, TransportAttendanceActions.DropOff, null, Guid.Parse(TestAuthHandler.TestUserId), markedAt);
			await services.GetRequiredService<IRepository<TransportAttendanceRun, Guid>>().InsertAsync(run);
			await unit.CompleteAsync();
		}
		var active = (await financeReader.GetFromJsonAsync<Result<TransportStudentProfileDto>>(url, JsonOptions))!.Data!;
		active.Assignment!.Id.ShouldBe(assignmentId);
		active.Assignment.Status.ShouldBe("Active");
		active.Assignment.ApplicationId.ShouldBe(applicationId);
		active.Assignment.Service.ShouldBe("Pickup");
		active.Request.ShouldBeNull();
		active.Fee!.Amount.ShouldBe(800m);
		active.Fee.FinanceSyncStatus.ShouldBe("Pending");
		active.Journeys.Length.ShouldBe(1);
		active.Journeys[0].ActualAt.ShouldBeNull();
		active.History.Requests[0].Status.ShouldBe("Approved");
		active.History.Assignments.Length.ShouldBe(1);
		using (var blocked = await Client.PostAsJsonAsync($"/api/transport/student-profile/{studentId}/discontinue/preview",
			new TransportDiscontinuationInput(yearId, assignmentId, empty.AsOfDate.AddDays(1), "Finance not yet synchronized", Guid.NewGuid()), JsonOptions))
		{
			blocked.StatusCode.ShouldBe(HttpStatusCode.OK);
			var blockedPlan = (await blocked.Content.ReadFromJsonAsync<Result<TransportDiscontinuationResult>>(JsonOptions))!.Data!;
			blockedPlan.CanConfirm.ShouldBeFalse();
			blockedPlan.FinanceStatus.ShouldBe("Blocked");
			blockedPlan.PreviewToken.ShouldBeNull();
		}
		var withoutFinance = (await restricted.GetFromJsonAsync<Result<TransportStudentProfileDto>>(url, JsonOptions))!.Data!;
		withoutFinance.Fee.ShouldBeNull();
		using var attendanceReader = CreateClientAs(Guid.Parse(TestAuthHandler.TestUserId));
		attendanceReader.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
			string.Join(",", requiredPermissions) + "," + ShikshaMitraSubmodulePermissions.Transport.Attendance.View + "," +
			ShikshaMitraSubmodulePermissions.Transport.Attendance.OfficeScopeView);
		var actual = (await attendanceReader.GetFromJsonAsync<Result<TransportStudentProfileDto>>(url, JsonOptions))!.Data!;
		actual.CanViewAttendance.ShouldBeTrue();
		actual.Journeys[0].AttendanceStatus.ShouldBe("DroppedOff");
		actual.Journeys[0].ActualAt.ShouldBe(markedAt);
		actual.History.Attendance[0].RunId.ShouldBe(runId);
		actual.History.Attendance[0].ScheduledTripId.ShouldBe(tripId);
		actual.Attention.ShouldContain("VehicleUnassigned");

		var futureAssignmentId = Guid.NewGuid();
		var futureEffectiveDate = empty.AsOfDate.AddDays(1);
		using (var scope = Factory.Services.CreateScope())
		{
			var services = scope.ServiceProvider;
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
			using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			var repository = services.GetRequiredService<IRepository<TransportMemberRouteAssignment, Guid>>();
			var existing = await repository.GetAsync(assignmentId);
			var effective = futureEffectiveDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
			existing.Close(effective, "Scheduled route transfer");
			await repository.UpdateAsync(existing);
			var futureRoute = new TransportRoute(Guid.NewGuid(), tenantId, mediumId, "Profile future route", "Profile future route", "Pickup", 5,
				null, null, "Profile stop", "School", null, null, null, null);
			futureRoute.SetAcademicYear(yearId);
			await services.GetRequiredService<IRepository<TransportRoute, Guid>>().InsertAsync(futureRoute);
			var future = new TransportMemberRouteAssignment(futureAssignmentId, tenantId, mediumId, existing.MemberId,
				futureRoute.Id, stop.Id, null, effective, 900m, null);
			future.SetAcademicYear(yearId);
			future.RecordServiceStops(stop.Id, null, existing.Id);
			await repository.InsertAsync(future);
			await unit.CompleteAsync();
		}
		var scheduled = (await financeReader.GetFromJsonAsync<Result<TransportStudentProfileDto>>(url, JsonOptions))!.Data!;
		scheduled.Assignment!.Id.ShouldBe(assignmentId);
		scheduled.Assignment.Status.ShouldBe("Active");
		scheduled.Assignment.EffectiveTo.ShouldBe(futureEffectiveDate);
		scheduled.UpcomingAssignment!.Id.ShouldBe(futureAssignmentId);
		scheduled.UpcomingAssignment.Status.ShouldBe("Scheduled");
		scheduled.UpcomingAssignment.EffectiveFrom.ShouldBe(futureEffectiveDate);
		scheduled.UpcomingAssignment.RouteName.ShouldBe("Profile future route");
		scheduled.Fee!.Amount.ShouldBe(800m);
		scheduled.History.Assignments.Length.ShouldBe(2);
	}
}
