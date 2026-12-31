using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.EntityFrameworkCore;
using ShikshaMitra.Academic.Notifications;
using ShikshaMitra.Academic.Performance;
using ShikshaMitra.Common;
using ShikshaMitra.Common.Responses;
using ShikshaMitra.Communication;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.HR;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Students;
using ShikshaMitra.Students.Portal;
using ShikshaMitra.Students.Records;
using ShikshaMitra.Students.StudentEnrollments;
using ShikshaMitra.Transport.Notifications;
using ShikshaMitra.TenantSettings.AcademicYears;
using Shouldly;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Data;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Timing;
using Volo.Abp.Uow;
using Xunit;
using static ShikshaMitra.Communication.Notifications.TransportNotificationEventKeys;

namespace ShikshaMitra.Transport;

[Collection(ApiTestCollection.Name)]
public sealed class TransportNotificationDeliveryApi_Tests
{
	private const string Root = "/api/transport/notifications";
	private const string Inbox = "/api/communication/notifications/me/inbox";
	private static readonly Guid School = Guid.Parse(TestAuthHandler.TestTenantId);
	private static readonly Guid Actor = Guid.Parse(TestAuthHandler.TestUserId);

	[AcademicPerformancePostgresFact]
	public async Task Cancellation_discussion_is_scoped_idempotent_and_closes_the_assignment_after_the_last_service_date()
	{
		await using var factory = new TransportNotificationApiFactory();
		using var admin = factory.CreateClient();
		var studentId = Guid.NewGuid();
		var guardianId = Guid.NewGuid();
		var otherStudentId = Guid.NewGuid();
		var otherGuardianId = Guid.NewGuid();
		var memberId = Guid.NewGuid();
		var assignmentId = Guid.NewGuid();
		// The selected school hierarchy can belong to a past or future academic year.
		await InTenantAsync(factory, async services =>
		{
			var year = await services.GetRequiredService<IRepository<AcademicYear, Guid>>().GetAsync(factory.SeededAcademicYearId);
			var serviceDate = DateOnly.FromDateTime(year.StartDate).AddDays(1);
			factory.Clock.Override = serviceDate.ToDateTime(new TimeOnly(12, 0), DateTimeKind.Utc);
		});
		var today = DateOnly.FromDateTime(factory.Clock.Now);
		var start = today.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
		var medium = $"?academicYearId={factory.SeededAcademicYearId}&academicMediumId={factory.SeededMediumId}";
		var stop = await PostResultAsync<TransportStopDto>(admin, $"/api/transport/stops{medium}",
			new CreateUpdateTransportStopDto { StopName = "Cancellation stop", Landmark = "Gate", ApproxKmFromSchool = 2 });
		var route = await PostResultAsync<TransportRouteDto>(admin, $"/api/transport/routes{medium}",
			new CreateUpdateTransportRouteDto { RouteName = "Cancellation route", RouteCode = "CANCEL", RouteType = "pickup",
				Distance = 2, StartPoint = "School", EndPoint = "Stop",
				PickupSchedule = new TransportScheduleDto { StartTime = start.AddHours(7), EndTime = start.AddHours(8) } });
		await InTenantAsync(factory, async services =>
		{
			var adminRole = await services.GetRequiredService<IIdentityRoleRepository>().FindByNormalizedNameAsync("ADMIN");
			adminRole ??= await InsertAsync(services, new IdentityRole(Guid.NewGuid(), "admin", School));
			var adminUser = await services.GetRequiredService<IRepository<IdentityUser, Guid>>().GetAsync(Actor);
			adminUser.AddRole(adminRole.Id);
			await services.GetRequiredService<IRepository<IdentityUser, Guid>>().UpdateAsync(adminUser, autoSave: true);
			foreach (var (childId, userId, label) in new[] { (studentId, guardianId, "guardian"), (otherStudentId, otherGuardianId, "other") })
			{
				await InsertAsync(services, new Student(childId, School, label, null, "Transport",
					factory.SeededAcademicYearId, factory.SeededBoardId, factory.SeededMediumId, factory.SeededMediumStageId,
					factory.SeededStandardId, factory.SeededDivisionId, status: StudentLifeCycleStatusEnum.Enrolled));
				await InsertAsync(services, StudentEnrollment.Create(Guid.NewGuid(), School, childId,
					factory.SeededAcademicYearId, factory.SeededStandardId, factory.SeededDivisionId));
				var account = new IdentityUser(userId, $"cancel-{label}", $"cancel-{label}@example.invalid", School);
				account.SetEmailConfirmed(true);
				await InsertAsync(services, account);
				await InsertAsync(services, new StudentPortalAccountLink(Guid.NewGuid(), School, childId, userId, "guardian", "mother", Actor));
			}
			var member = new TransportMember(memberId, School, factory.SeededMediumId, TransportMemberType.Student,
				studentId, null, "Guardian Transport", null, null, null, null, null, null, null);
			member.SetAcademicYear(factory.SeededAcademicYearId);
			member.Activate(route.Id, stop.Id, start, null);
			await InsertAsync(services, member);
			var assignment = new TransportMemberRouteAssignment(assignmentId, School, factory.SeededMediumId, memberId,
				route.Id, stop.Id, null, start, null, null);
			assignment.SetAcademicYear(factory.SeededAcademicYearId);
			await InsertAsync(services, assignment);
		});
		using var guardian = Recipient(factory, guardianId, "Guardian");
		using var other = Recipient(factory, otherGuardianId, "Guardian");
		var root = $"/api/mobile/v1/students/{studentId:D}/transport";
		var input = new TransportCancellationCreateInput { AcademicYearId = factory.SeededAcademicYearId,
			LastServiceDate = today, Reason = "Moving elsewhere", RequestId = Guid.NewGuid() };
		var request = await PostResultAsync<TransportCancellationDto>(guardian, root + "/cancellation/requests", input);
		request.Status.ShouldBe("Pending");
		(await PostResultAsync<TransportCancellationDto>(guardian, root + "/cancellation/requests", input)).Id.ShouldBe(request.Id);
		using var forbidden = await other.GetAsync($"{root}/cancellation/requests/{request.Id:D}");
		forbidden.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		var staffThread = $"/api/transport/requests/{request.Id:D}/messages";
		var familyThread = $"{root}/requests/{request.Id:D}/messages";
		var message = new TransportRequestMessageInput { ClientMessageId = Guid.NewGuid(), Text = "Please confirm the last service date." };
		var reply = await PostResultAsync<TransportRequestMessageDto>(admin, staffThread, message);
		(await PostResultAsync<TransportRequestMessageDto>(admin, staffThread, message)).Id.ShouldBe(reply.Id);
		var thread = (await guardian.GetFromJsonAsync<Result<TransportRequestMessagePageDto>>(familyThread))!.Data!;
		thread.TotalCount.ShouldBe(2);
		thread.UnreadCount.ShouldBe(1);
		thread.Items.Single(row => row.Id == reply.Id).Text.ShouldBe(message.Text);
		(await PostResultAsync<TransportRequestMessageDto>(guardian, familyThread,
			new TransportRequestMessageInput { ClientMessageId = Guid.NewGuid(), Text = "Yes, the date is correct." })).SenderRole.ShouldBe("Parent");
		using var marked = await guardian.PostAsync(familyThread + "/read", null);
		marked.StatusCode.ShouldBe(HttpStatusCode.OK);
		(await guardian.GetFromJsonAsync<Result<TransportRequestMessagePageDto>>(familyThread))!.Data!.UnreadCount.ShouldBe(0);
		using var denied = await other.GetAsync(familyThread);
		denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		var preview = await PostResultAsync<TransportCancellationPreviewDto>(admin, $"/api/transport/cancellations/{request.Id:D}/preview",
			new TransportCancellationPreviewInput { AcademicYearId = factory.SeededAcademicYearId, LastServiceDate = today });
		preview.CanApprove.ShouldBeTrue();
		var approved = await PostResultAsync<TransportCancellationDto>(admin,
			$"/api/transport/cancellations/{request.Id:D}/decision?academicYearId={factory.SeededAcademicYearId:D}",
			new TransportCancellationDecisionInput { Status = "Approved", EffectiveLastServiceDate = today, PreviewToken = preview.PreviewToken });
		approved.Status.ShouldBe("Approved");
		approved.EffectiveLastServiceDate.ShouldBe(today);
		await InTenantAsync(factory, async services =>
		{
			var assignment = await services.GetRequiredService<IRepository<TransportMemberRouteAssignment, Guid>>().GetAsync(assignmentId);
			assignment.EffectiveTo.ShouldBe(today.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
		});
	}

	[AcademicPerformancePostgresFact]
	public async Task Transport_workflows_deliver_operational_notices_to_their_actual_recipients()
	{
		await using var factory = new TransportNotificationApiFactory();
		using var admin = factory.CreateClient();
		var studentId = Guid.NewGuid();
		var guardianId = Guid.NewGuid();
		var studentAccountId = Guid.NewGuid();
		var otherGuardianId = Guid.NewGuid();
		var driverId = Guid.NewGuid();
		var otherDriverId = Guid.NewGuid();
		var conductorId = Guid.NewGuid();
		Guid employeeId = Guid.Empty;
		Guid conductorEmployeeId = Guid.Empty;
		await InTenantAsync(factory, async services =>
		{
			var years = services.GetRequiredService<IRepository<AcademicYear, Guid>>();
			var year = await years.GetAsync(factory.SeededAcademicYearId);
			var today = DateTime.UtcNow.Date;
			if (year.StartDate.Date > today || year.EndDate.Date < today.AddDays(3))
			{
				var start = year.StartDate.Date > today ? today.AddDays(-1) : year.StartDate;
				var end = year.EndDate.Date < today.AddDays(3) ? today.AddDays(3) : year.EndDate;
				await (await years.GetQueryableAsync()).Where(row => row.Id == year.Id)
					.ExecuteUpdateAsync(setters => setters.SetProperty(row => row.StartDate, start).SetProperty(row => row.EndDate, end));
			}
			var adminRole = await services.GetRequiredService<IIdentityRoleRepository>().FindByNormalizedNameAsync("ADMIN");
			adminRole ??= await InsertAsync(services, new IdentityRole(Guid.NewGuid(), "admin", School));
			var adminUser = await services.GetRequiredService<IRepository<IdentityUser, Guid>>().GetAsync(Actor);
			adminUser.AddRole(adminRole.Id);
			await services.GetRequiredService<IRepository<IdentityUser, Guid>>().UpdateAsync(adminUser, autoSave: true);
			var student = new Student(studentId, School, "Transport", null, "Fixture",
				factory.SeededAcademicYearId, factory.SeededBoardId, factory.SeededMediumId,
				factory.SeededMediumStageId, factory.SeededStandardId, factory.SeededDivisionId,
				status: StudentLifeCycleStatusEnum.Enrolled);
			student.UpdateFamilyInfo(new("Other guardian", null, null, "other@example.invalid", null, null, null, null, null, null, null, null, null),
				new("Primary guardian", null, null, "primary@example.invalid", null, null, null, null, null, null, null, null, null), null, []);
			StudentFamilyContactSelection.Select(student, "mother");
			await InsertAsync(services, student);
			var legacyAccess = new StudentRecordLegacyOverride(Guid.NewGuid(), School, studentId, Actor,
				"Verified historical enrollment in the Transport notice fixture", null);
			legacyAccess.Decide(Guid.NewGuid(), true, "Reviewed fixture", DateTime.UtcNow);
			await InsertAsync(services, legacyAccess);
			await InsertAsync(services, StudentEnrollment.Create(Guid.NewGuid(), School, studentId,
				factory.SeededAcademicYearId, factory.SeededStandardId, factory.SeededDivisionId));
			var unrelatedStudentId = Guid.NewGuid();
			await InsertAsync(services, new Student(unrelatedStudentId, School, "Other", null, "Fixture",
				factory.SeededAcademicYearId, factory.SeededBoardId, factory.SeededMediumId,
				factory.SeededMediumStageId, factory.SeededStandardId, factory.SeededDivisionId,
				status: StudentLifeCycleStatusEnum.Enrolled));
			foreach (var (id, childId, relationship) in new[]
			{
				(guardianId, studentId, "mother"), (otherGuardianId, unrelatedStudentId, "father")
			})
			{
				var user = new IdentityUser(id, $"transport-{relationship}", $"{relationship}@example.invalid", School);
				user.SetEmailConfirmed(true);
				await InsertAsync(services, user);
				await InsertAsync(services, new StudentPortalAccountLink(Guid.NewGuid(), School, childId, id, "guardian", relationship, Actor));
			}
			var studentAccount = new IdentityUser(studentAccountId, "transport-student", "transport-student@example.invalid", School);
			studentAccount.SetEmailConfirmed(true);
			await InsertAsync(services, studentAccount);
			await InsertAsync(services, new StudentPortalAccountLink(Guid.NewGuid(), School, studentId, studentAccountId, "student", "self", Actor));
			var role = new IdentityRole(Guid.NewGuid(), "transport-driver-test", School);
			role.SetProperty(EmployeeRoleAudience.ExtraPropertyName, EmployeeRoleAudience.Employee);
			role.SetProperty(EmployeeGroupAudience.ExtraPropertyName, EmployeeGroupAudience.NonTeaching);
			role.SetProperty(EmployeeOnboardingRoleAssignment.ExtraPropertyName, true);
			await InsertAsync(services, role);
			foreach (var (id, suffix, pan, aadhaar) in new[]
			{
				(driverId, "assigned", "TRAAS1234F", "123456789012"),
				(otherDriverId, "unassigned", "TRAUS1234F", "123456789013"),
				(conductorId, "conductor", "TRACS1234F", "123456789014")
			})
			{
				await InsertAsync(services, new IdentityUser(id, $"driver-{suffix}", $"driver-{suffix}@example.invalid", School));
				var employee = await services.GetRequiredService<EmployeeManager>().CreateEmployeeAsync(id, role.Id,
					"Transport", suffix, null, "TD", EmployeeStatusType.Active, new DateOnly(1990, 1, 1),
					panNo: pan, adharNo: aadhaar, employeeGroup: EmployeeGroupType.NonTeaching);
				await services.GetRequiredService<IEmployeeRepository>().InsertAsync(employee, autoSave: true);
				await InsertAsync(services, new UserScopeAssignment(Guid.NewGuid(), School, userId: id,
					academicYearId: factory.SeededAcademicYearId));
				if (id == driverId) employeeId = employee.Id;
				if (id == conductorId) conductorEmployeeId = employee.Id;
			}
		});

		foreach (var eventKey in new[] { Approved, Rejected, DriverAssigned, MaintenanceRecorded, Submitted, RouteAssigned, StaffAdded,
			RouteCreated, StopCreated, VehicleRegistered, Boarded, DroppedOff, DidNotRide, ComplianceExpiring, ComplianceExpired,
			ReviewRequested, AttendanceCorrected, OnHold, Cancelled, MembershipEnded, MembershipActivated,
			ConductorAssigned, RouteStopAdded, StopChanged })
			await ConfigureAsync(admin, eventKey, eventKey == Boarded);

		var medium = $"?academicMediumId={factory.SeededMediumId}";
		var stop = await PostResultAsync<TransportStopDto>(admin, $"/api/transport/stops{medium}",
			new CreateUpdateTransportStopDto { StopName = "Notification stop", Landmark = "School gate", ApproxKmFromSchool = 2 });
		var route = await PostResultAsync<TransportRouteDto>(admin, $"/api/transport/routes{medium}",
			new CreateUpdateTransportRouteDto
			{
				RouteName = "Notification route", RouteCode = "NOTIFY", RouteType = "pickup", Distance = 2,
				StartPoint = "School", EndPoint = "Stop",
				PickupSchedule = new TransportScheduleDto
				{
					StartTime = DateTimeOffset.UtcNow.Date.AddHours(7), EndTime = DateTimeOffset.UtcNow.Date.AddHours(8)
				}
			});
		_ = await PostResultAsync<List<TransportRouteStopDto>>(admin, $"/api/transport/routes/{route.Id}/stops{medium}",
			new AssignTransportRouteStopsDto { Stops = [new() { StopId = stop.Id, Order = 1,
				ExpectedArrivalTime = DateTimeOffset.UtcNow.Date.AddHours(7).AddMinutes(10),
				ExpectedDepartureTime = DateTimeOffset.UtcNow.Date.AddHours(7).AddMinutes(15) }] });

		var vehicleTypes = (await admin.GetFromJsonAsync<Result<List<TransportOptionDto>>>($"/api/transport/vehicle-types/options{medium}"))!.Data!;
		var fuels = (await admin.GetFromJsonAsync<Result<List<TransportOptionDto>>>($"/api/transport/fuel-types/options{medium}"))!.Data!;
		var vehicle = await PostResultAsync<TransportVehicleDto>(admin, $"/api/transport/vehicles{medium}",
			new CreateUpdateTransportVehicleDto
			{
				RegistrationNo = "GJ01QA1234", VehicleNo = "QA1234", VehicleName = "Notification fleet",
				VehicleTypeId = vehicleTypes.First().Id, FuelTypeId = fuels.First().Id, VehicleCompany = "Tata",
				Model = "Starbus", YearOfManufacture = "2024", SeatingCapacity = 40, VehicleColor = "Yellow",
				SchoolAssignedNo = "QA1234", Owner = "School"
			});
		var driver = await PostResultAsync<TransportStaffDto>(admin, $"/api/transport/staff{medium}",
			new CreateUpdateTransportStaffDto { EmployeeId = employeeId, Role = TransportStaffRole.Driver,
				LicenseNo = "DL-QA-NOTICE", LicenseExpiryDate = DateTime.UtcNow.Date.AddYears(3), ExperienceYears = 5 });
		var conductor = await PostResultAsync<TransportStaffDto>(admin, $"/api/transport/staff{medium}",
			new CreateUpdateTransportStaffDto { EmployeeId = conductorEmployeeId, Role = TransportStaffRole.Conductor, ExperienceYears = 2 });
		_ = await PostResultAsync<TransportRouteAssignmentDto>(admin, $"/api/transport/routes/{route.Id}/vehicle-assignment{medium}",
			new AssignTransportRouteVehicleDto { VehicleId = vehicle.Id, DriverStaffId = driver.Id, ConductorStaffId = conductor.Id, EffectiveFrom = DateTime.UtcNow.Date });
		var newStop = await PostResultAsync<TransportStopDto>(admin, $"/api/transport/stops{medium}",
			new CreateUpdateTransportStopDto { StopName = "Second notification stop", Landmark = "Second gate", ApproxKmFromSchool = 3 });
		_ = await PostResultAsync<List<TransportRouteStopDto>>(admin, $"/api/transport/routes/{route.Id}/stops{medium}",
			new AssignTransportRouteStopsDto { Stops = [
				new() { StopId = stop.Id, Order = 1, ExpectedArrivalTime = DateTimeOffset.UtcNow.Date.AddHours(7).AddMinutes(10), ExpectedDepartureTime = DateTimeOffset.UtcNow.Date.AddHours(7).AddMinutes(15) },
				new() { StopId = newStop.Id, Order = 2, ExpectedArrivalTime = DateTimeOffset.UtcNow.Date.AddHours(7).AddMinutes(20), ExpectedDepartureTime = DateTimeOffset.UtcNow.Date.AddHours(7).AddMinutes(25) }] });

		using (var maintenance = new MultipartFormDataContent())
		{
			maintenance.Add(new StringContent("QA inspection"), "serviceType");
			maintenance.Add(new StringContent(DateTime.UtcNow.ToString("O")), "serviceDate");
			using var response = await admin.PostAsync($"/api/transport/vehicles/{vehicle.Id}/maintenance-records{medium}", maintenance);
			response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
		}

		var rejected = await NewRequestAsync();
		await RunQueueAsync(factory);
		await PutAsync<TransportApplicationDto>(admin, $"/api/transport/applications/{rejected.Id}/status{medium}",
			new ChangeTransportApplicationStatusDto { Status = TransportApplicationStatus.Rejected, Remarks = "QA rejection" });
		var cancelled = await NewRequestAsync();
		await RunQueueAsync(factory);
		await PutAsync<TransportApplicationDto>(admin, $"/api/transport/applications/{cancelled.Id}/status{medium}",
			new ChangeTransportApplicationStatusDto { Status = TransportApplicationStatus.Hold, Remarks = "QA hold" });
		await RunQueueAsync(factory);
		await PutAsync<TransportApplicationDto>(admin, $"/api/transport/applications/{cancelled.Id}/status{medium}",
			new ChangeTransportApplicationStatusDto { Status = TransportApplicationStatus.Cancelled, Remarks = "QA cancellation" });
		var approved = await NewRequestAsync();
		await RunQueueAsync(factory);
		await PutAsync<TransportApplicationDto>(admin, $"/api/transport/applications/{approved.Id}/route-stop{medium}",
			new AssignTransportApplicationRouteStopDto { RouteId = route.Id, StopId = stop.Id });
		var approval = new ChangeTransportApplicationStatusDto { Status = TransportApplicationStatus.Approved, Remarks = "QA approval" };
		var accepted = await PutAsync<TransportApplicationDto>(admin, $"/api/transport/applications/{approved.Id}/status{medium}", approval);
		accepted.Status.ShouldBe(TransportApplicationStatus.Approved);
		_ = await PutAsync<TransportApplicationDto>(admin, $"/api/transport/applications/{approved.Id}/status{medium}", approval);

		await RunQueueAsync(factory);
		var change = await PostResultAsync<TransportApplicationDto>(admin, $"/api/transport/applications{medium}",
			new CreateUpdateTransportApplicationDto { ApplicationType = TransportApplicationType.StopChange, MemberType = TransportMemberType.Student,
				MemberId = accepted.MemberId, StudentId = studentId, RequestedStopId = newStop.Id, PickupType = "Pickup" });
		await RunQueueAsync(factory);
		await PutAsync<TransportApplicationDto>(admin, $"/api/transport/applications/{change.Id}/route-stop{medium}",
			new AssignTransportApplicationRouteStopDto { RouteId = route.Id, StopId = newStop.Id });
		var changed = await PutAsync<TransportApplicationDto>(admin, $"/api/transport/applications/{change.Id}/status{medium}", approval);
		var tripIds = new[] { Guid.NewGuid(), Guid.NewGuid() };
		var memberId = accepted.MemberId!.Value;
		var serviceDate = DateOnly.FromDateTime(DateTime.UtcNow);
		await InTenantAsync(factory, async services =>
		{
			var year = await services.GetRequiredService<IRepository<AcademicYear, Guid>>().GetAsync(factory.SeededAcademicYearId);
			serviceDate = DateOnly.FromDateTime(year.StartDate);
			foreach (var tripId in tripIds)
			{
				var trip = new TransportScheduledTrip(tripId, School, Guid.Empty, route.Id, "QA trip", "Pickup",
					[1, 2, 3, 4, 5], new TimeOnly(7, 0), new TimeOnly(8, 0), 40, vehicle.Id, driver.Id, null, false);
				trip.SetAcademicYear(factory.SeededAcademicYearId);
				await InsertAsync(services, trip);
				await InsertAsync(services, new TransportAttendanceRun(Guid.NewGuid(), School, factory.SeededAcademicYearId, trip,
					serviceDate, "QA route", vehicle.VehicleNo, [new(stop.Id, "School gate", null, true)],
					[new(memberId, "Test rider", null, null, stop.Id, stop.Id)], Actor, DateTimeOffset.UtcNow));
			}
			var compliance = new TransportVehicleCompliance(Guid.NewGuid(), School, Guid.Empty, vehicle.Id);
			compliance.SetAcademicYear(factory.SeededAcademicYearId);
			compliance.UpdateDetails("QA insurance", "QA-1", DateTime.UtcNow.Date.AddYears(-1), DateTime.UtcNow.Date.AddDays(5), null,
				"QA-PUC", DateTime.UtcNow.Date.AddMonths(-6), DateTime.UtcNow.Date.AddDays(-2), null, null, null, null, null);
			await InsertAsync(services, compliance);
		});
		var attendanceScope = $"?academicMediumId={factory.SeededMediumId}&academicYearId={factory.SeededAcademicYearId}&date={serviceDate:yyyy-MM-dd}";
		async Task MarkAsync(Guid tripId, string action, string? reason = null)
		{
			var path = $"/api/transport/attendance/{tripId}";
			var detail = (await admin.GetFromJsonAsync<Result<TransportAttendanceDetailDto>>(path + attendanceScope))!.Data!;
			await PutAsync<TransportAttendanceDetailDto>(admin, path + "/mark" + attendanceScope,
				new MarkTransportAttendanceDto { Version = detail.Version!, MemberId = memberId, StopId = stop.Id, Action = action, Reason = reason });
		}
		await MarkAsync(tripIds[0], TransportAttendanceActions.Board);
		await MarkAsync(tripIds[0], TransportAttendanceActions.DropOff);
		await MarkAsync(tripIds[1], TransportAttendanceActions.DidNotRide, "QA absence");

		await InTenantAsync(factory, async services =>
		{
			var now = DateTimeOffset.UtcNow;
			var source = services.GetServices<INotificationDueSource>().Single(x => x.SourceType == ComplianceSource);
			var candidates = await source.ReadPageAsync(new(School, now, now, null, 20), CancellationToken.None);
			candidates.Candidates.Select(x => x.EventKey).ShouldBe(new[] { ComplianceExpiring, ComplianceExpired }, ignoreOrder: true);
			candidates.Candidates.ShouldAllBe(x => x.Scope.AcademicYearId == factory.SeededAcademicYearId &&
				x.Scope.BoardId == null && x.Scope.MediumId == null);
			foreach (var candidate in candidates.Candidates)
			{
				var rule = (await services.GetRequiredService<IRepository<NotificationRule, Guid>>().GetListAsync(x => x.EventKey == candidate.EventKey)).Single();
				var writer = services.GetRequiredService<INotificationIntentWriter>();
				await writer.WriteAsync(new(candidate.EventKey, ComplianceSource, candidate.SourceId, candidate.SourceRevision, now, [],
					DueAt: candidate.OccurrenceAt, ExpiresAt: candidate.ExpiresAt,
					DueOccurrence: new(candidate.Scope, candidate.OccurrenceAt, rule.Id, rule.Revision)), CancellationToken.None);
			}
		});
		await RunQueueAsync(factory);
		await RunQueueAsync(factory);
		await MarkAsync(tripIds[1], TransportAttendanceActions.UndoDidNotRide, "Corrected QA absence");
		await RunQueueAsync(factory);
		var profile = (await admin.GetFromJsonAsync<Result<TransportStudentProfileDto>>(
			$"/api/transport/student-profile/{studentId}?academicYearId={factory.SeededAcademicYearId}"))!.Data!;
		var discontinuePath = $"/api/transport/student-profile/{studentId}/discontinue";
		profile.Assignment.ShouldNotBeNull().ApplicationId.ShouldBe(changed.Id);
		var stopRequest = new TransportDiscontinuationInput(factory.SeededAcademicYearId, profile.Assignment!.Id,
			profile.AsOfDate, "QA deactivation", Guid.NewGuid());
		var preview = await PostResultAsync<TransportDiscontinuationResult>(admin, discontinuePath + "/preview", stopRequest);
		preview.CanConfirm.ShouldBeTrue(preview.BlockedReason);
		var stopped = await PostResultAsync<TransportDiscontinuationResult>(admin, discontinuePath,
			stopRequest with { PreviewToken = preview.PreviewToken });
		factory.Clock.Override = stopped.EffectiveEndDate.ToDateTime(new TimeOnly(12, 0), DateTimeKind.Utc);
		using (var activationScope = factory.Services.CreateScope())
			await activationScope.ServiceProvider.GetRequiredService<TransportDiscontinuationActivationJob>()
				.ExecuteAsync(new(School, stopRequest.AssignmentId, stopRequest.RequestId));
		await RunQueueAsync(factory);
		var restarted = await NewRequestAsync();
		await RunQueueAsync(factory);
		await PutAsync<TransportApplicationDto>(admin, $"/api/transport/applications/{restarted.Id}/route-stop{medium}",
			new AssignTransportApplicationRouteStopDto { RouteId = route.Id, StopId = newStop.Id });
		await PutAsync<TransportApplicationDto>(admin, $"/api/transport/applications/{restarted.Id}/status{medium}", approval);
		await RunQueueAsync(factory);
		using var guardian = Recipient(factory, guardianId, "Guardian");
		using var otherGuardian = Recipient(factory, otherGuardianId, "Guardian");
		using var assignedDriver = Recipient(factory, driverId, "transport-driver-test");
		using var unassignedDriver = Recipient(factory, otherDriverId, "transport-driver-test");
		var primaryNotices = (await guardian.GetFromJsonAsync<PagedResultDto<NotificationInboxItemDto>>(Inbox + "?maxResultCount=100"))!.Items;
		primaryNotices.Select(x => x.Title).ShouldBe(new[] { "Transport request approved", "Transport request approved", "Transport request rejected",
			"Transport request received", "Transport request received", "Transport request received", "Transport request received",
			"Transport request on hold", "Transport request cancelled", "Student route assigned", "Transport stop changed",
			"Student boarded transport", "Student dropped off", "Student did not ride", "Transport attendance corrected",
			"Transport membership ended", "Transport membership activated", "Transport request received", "Transport request approved",
			"Student route assigned" }, ignoreOrder: true);
		(await otherGuardian.GetFromJsonAsync<PagedResultDto<NotificationInboxItemDto>>(Inbox + "?maxResultCount=100"))!.Items.ShouldBeEmpty();
		using var studentAccountClient = Recipient(factory, studentAccountId, "Student");
		var studentNotices = (await studentAccountClient.GetFromJsonAsync<PagedResultDto<NotificationInboxItemDto>>(Inbox + "?maxResultCount=100"))!.Items;
		studentNotices.Select(x => x.Title).ShouldBe(new[] { "Student boarded transport" });
		studentNotices.Single().StudentId.ShouldBe(studentId);
		const string unread = "/api/communication/notifications/me/unread-count";
		(await guardian.GetFromJsonAsync<NotificationUnreadCountDto>(unread))!.UnreadCount.ShouldBe(primaryNotices.Count);
		(await studentAccountClient.GetFromJsonAsync<NotificationUnreadCountDto>(unread))!.UnreadCount.ShouldBe(1);
		(await otherGuardian.GetFromJsonAsync<NotificationUnreadCountDto>(unread))!.UnreadCount.ShouldBe(0);
		var driverNotices = (await assignedDriver.GetFromJsonAsync<PagedResultDto<NotificationInboxItemDto>>(Inbox + "?maxResultCount=100"))!.Items;
		driverNotices.Select(x => x.Title).ShouldBe(new[] { "Transport route assigned", "Vehicle maintenance recorded", "Transport staff enrolled", "Stop added to your route" }, ignoreOrder: true);
		(await unassignedDriver.GetFromJsonAsync<PagedResultDto<NotificationInboxItemDto>>(Inbox + "?maxResultCount=100"))!.Items.ShouldBeEmpty();
		using var assignedConductor = Recipient(factory, conductorId, "transport-driver-test");
		(await assignedConductor.GetFromJsonAsync<PagedResultDto<NotificationInboxItemDto>>(Inbox + "?maxResultCount=100"))!.Items
			.Select(x => x.Title).ShouldBe(new[] { "Transport staff enrolled", "Transport route assigned to conductor" }, ignoreOrder: true);
		var officeNotices = (await admin.GetFromJsonAsync<PagedResultDto<NotificationInboxItemDto>>(Inbox + "?maxResultCount=100"))!.Items;
		officeNotices.Select(x => x.Title).ShouldBe(new[] { "New transport route created", "New transport stop created", "New transport stop created",
			"Transport vehicle registered", "Vehicle compliance expires soon", "Vehicle compliance expired", "Transport request awaiting review",
			"Transport request awaiting review", "Transport request awaiting review", "Transport request awaiting review", "Transport request awaiting review" }, ignoreOrder: true);
		officeNotices.Single(x => x.Title == "Vehicle compliance expires soon").Body.ShouldContain("insurance");
		var history = (await admin.GetFromJsonAsync<PagedResultDto<TransportNotificationHistoryItemDto>>(
			$"{Root}/history?academicYearId={factory.SeededAcademicYearId}&maxResultCount=100"))!.Items;
		history.Where(x => StaffSelector(x.EventKey) != Office).Select(x => x.EventKey).ShouldBe(new[]
		{
			Approved, Approved, Rejected, Submitted, Submitted, Submitted, Submitted, OnHold, Cancelled, RouteAssigned, StopChanged,
			DriverAssigned, ConductorAssigned, RouteStopAdded, MaintenanceRecorded, StaffAdded, StaffAdded,
			// Boarding is enabled for both the guardian and the student account.
			Boarded, Boarded, DroppedOff, DidNotRide, AttendanceCorrected, MembershipEnded, MembershipActivated, Submitted, Approved, RouteAssigned
		}, ignoreOrder: true);
		history.Where(x => StaffSelector(x.EventKey) == Office).Select(x => x.EventKey).Distinct().ShouldBe(new[]
		{
			RouteCreated, StopCreated, VehicleRegistered, ComplianceExpiring, ComplianceExpired, ReviewRequested
		}, ignoreOrder: true);
		history.ShouldAllBe(x => x.DeliveryStatus == NotificationDispatchState.Delivered);

		async Task<TransportApplicationDto> NewRequestAsync() => await PostResultAsync<TransportApplicationDto>(
			admin, $"/api/transport/applications{medium}",
			new CreateUpdateTransportApplicationDto { ApplicationType = TransportApplicationType.NewEnrollment,
				MemberType = TransportMemberType.Student, StudentId = studentId, RequestedStopId = stop.Id, PickupType = "Pickup" });
	}

	private static async Task ConfigureAsync(HttpClient client, string eventKey, bool includeStudent = false)
	{
		using var initialized = await client.PostAsJsonAsync($"{Root}/templates/initialize-defaults", new { eventKey });
		initialized.StatusCode.ShouldBe(HttpStatusCode.OK, await initialized.Content.ReadAsStringAsync());
		var drafts = (await client.GetFromJsonAsync<PagedResultDto<NotificationTemplateDto>>($"{Root}/templates?eventKey={eventKey}"))!.Items;
		var draft = drafts.Single(row => row.RecipientKind != "StudentAccount");
		var input = new PreviewNotificationTemplateDraftDto(eventKey, draft.RecipientKind, draft.Channel, draft.LanguageCode, draft.Subject, draft.Body);
		using var preview = await client.PostAsJsonAsync($"{Root}/templates/preview", input);
		preview.StatusCode.ShouldBe(HttpStatusCode.OK, await preview.Content.ReadAsStringAsync());
		(await preview.Content.ReadFromJsonAsync<NotificationTemplatePreviewDto>())!.Rendered.IsSuccess.ShouldBeTrue();
		using var publish = await client.PostAsJsonAsync($"{Root}/templates/{draft.TemplateId}/publish",
			new NotificationTemplateRevisionCommandDto(draft.RevisionId, draft.ConcurrencyStamp));
		publish.StatusCode.ShouldBe(HttpStatusCode.OK, await publish.Content.ReadAsStringAsync());
		Guid? studentTemplateId = null;
		if (includeStudent)
		{
			var studentDraft = drafts.Single(row => row.RecipientKind == "StudentAccount");
			using var publishStudent = await client.PostAsJsonAsync($"{Root}/templates/{studentDraft.TemplateId}/publish",
				new NotificationTemplateRevisionCommandDto(studentDraft.RevisionId, studentDraft.ConcurrencyStamp));
			publishStudent.StatusCode.ShouldBe(HttpStatusCode.OK, await publishStudent.Content.ReadAsStringAsync());
			studentTemplateId = studentDraft.TemplateId;
		}
		using var rule = await client.PutAsJsonAsync($"{Root}/rules/{eventKey}",
			new SaveTransportNotificationRuleDto(new AcademicNotificationScopeDto(), true, draft.TemplateId, null, includeStudent, studentTemplateId));
		rule.StatusCode.ShouldBe(HttpStatusCode.OK, await rule.Content.ReadAsStringAsync());
	}

	private static async Task<T> PostResultAsync<T>(HttpClient client, string path, object body)
	{
		using var response = await client.PostAsJsonAsync(path, body);
		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
		return (await response.Content.ReadFromJsonAsync<Result<T>>())!.Data!;
	}

	private static async Task<T> PutAsync<T>(HttpClient client, string path, object body)
	{
		using var response = await client.PutAsJsonAsync(path, body);
		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
		return (await response.Content.ReadFromJsonAsync<Result<T>>())!.Data!;
	}

	private static Task<T> InsertAsync<T>(IServiceProvider services, T entity) where T : class, IEntity<Guid> =>
		services.GetRequiredService<IRepository<T, Guid>>().InsertAsync(entity, autoSave: true);

	private static async Task InTenantAsync(TransportNotificationApiFactory factory, Func<IServiceProvider, Task> action)
	{
		using var scope = factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(School);
		using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: true);
		await action(services);
		await unit.CompleteAsync();
	}

	private static async Task RunQueueAsync(TransportNotificationApiFactory factory)
	{
		using var scope = factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(School);
		await services.GetRequiredService<NotificationTenantQueueRunner>().RunAsync(100, CancellationToken.None);
	}

	private static HttpClient Recipient(TransportNotificationApiFactory factory, Guid id, string role)
	{
		var client = factory.CreateClient();
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestUserIdHeader, id.ToString());
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestRolesHeader, role);
		return client;
	}

	private sealed class TransportNotificationApiFactory : AcademicPerformancePostgresTestFactory
	{
		public NoticeClock Clock { get; } = new();

		protected override void ConfigureWebHost(IWebHostBuilder builder)
		{
			base.ConfigureWebHost(builder);
			builder.ConfigureAppConfiguration(configuration => configuration.AddInMemoryCollection(new Dictionary<string, string?>
			{
				["App:ClientUrl"] = "https://school.example.invalid"
			}));
			builder.ConfigureTestServices(services => services.Replace(ServiceDescriptor.Singleton<IClock>(Clock)));
		}
	}

	private sealed class NoticeClock : IClock
	{
		public DateTime? Override { get; set; }
		public DateTime Now => Override ?? DateTime.UtcNow;
		public DateTimeKind Kind => DateTimeKind.Utc;
		public bool SupportsMultipleTimezone => false;
		public DateTime ConvertToUserTime(DateTime value) => value;
		public DateTimeOffset ConvertToUserTime(DateTimeOffset value) => value;
		public DateTime ConvertToUtc(DateTime value) => value.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(value, DateTimeKind.Utc) : value.ToUniversalTime();
		public DateTime Normalize(DateTime value) => ConvertToUtc(value);
	}
}
