using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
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
using ShikshaMitra.Students.StudentEnrollments;
using ShikshaMitra.Transport.Notifications;
using Shouldly;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Data;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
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
	public async Task Transport_workflows_deliver_four_notices_to_their_actual_recipients()
	{
		await using var factory = new TransportNotificationApiFactory();
		using var admin = factory.CreateClient();
		var studentId = Guid.NewGuid();
		var guardianId = Guid.NewGuid();
		var otherGuardianId = Guid.NewGuid();
		var driverId = Guid.NewGuid();
		var otherDriverId = Guid.NewGuid();
		Guid employeeId = Guid.Empty;
		await InTenantAsync(factory, async services =>
		{
			var student = new Student(studentId, School, "Transport", null, "Fixture",
				factory.SeededAcademicYearId, factory.SeededBoardId, factory.SeededMediumId,
				factory.SeededMediumStageId, factory.SeededStandardId, factory.SeededDivisionId,
				status: StudentLifeCycleStatusEnum.Enrolled);
			student.UpdateFamilyInfo(new("Other guardian", null, null, "other@example.invalid", null, null, null, null, null, null, null, null, null),
				new("Primary guardian", null, null, "primary@example.invalid", null, null, null, null, null, null, null, null, null), null, []);
			StudentFamilyContactSelection.Select(student, "mother");
			await InsertAsync(services, student);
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
			var role = new IdentityRole(Guid.NewGuid(), "transport-driver-test", School);
			role.SetProperty(EmployeeRoleAudience.ExtraPropertyName, EmployeeRoleAudience.Employee);
			role.SetProperty(EmployeeGroupAudience.ExtraPropertyName, EmployeeGroupAudience.NonTeaching);
			role.SetProperty(EmployeeOnboardingRoleAssignment.ExtraPropertyName, true);
			await InsertAsync(services, role);
			foreach (var (id, suffix, pan, aadhaar) in new[]
			{
				(driverId, "assigned", "TRAAS1234F", "123456789012"),
				(otherDriverId, "unassigned", "TRAUS1234F", "123456789013")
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
			}
		});

		foreach (var eventKey in new[] { Approved, Rejected, DriverAssigned, MaintenanceRecorded })
			await ConfigureAsync(admin, eventKey);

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
		_ = await PostResultAsync<TransportRouteAssignmentDto>(admin, $"/api/transport/routes/{route.Id}/vehicle-assignment{medium}",
			new AssignTransportRouteVehicleDto { VehicleId = vehicle.Id, DriverStaffId = driver.Id, EffectiveFrom = DateTime.UtcNow.Date });

		using (var maintenance = new MultipartFormDataContent())
		{
			maintenance.Add(new StringContent("QA inspection"), "serviceType");
			maintenance.Add(new StringContent(DateTime.UtcNow.ToString("O")), "serviceDate");
			using var response = await admin.PostAsync($"/api/transport/vehicles/{vehicle.Id}/maintenance-records{medium}", maintenance);
			response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
		}

		var rejected = await NewRequestAsync();
		await PutAsync<TransportApplicationDto>(admin, $"/api/transport/applications/{rejected.Id}/status{medium}",
			new ChangeTransportApplicationStatusDto { Status = TransportApplicationStatus.Rejected, Remarks = "QA rejection" });
		var approved = await NewRequestAsync();
		await PutAsync<TransportApplicationDto>(admin, $"/api/transport/applications/{approved.Id}/route-stop{medium}",
			new AssignTransportApplicationRouteStopDto { RouteId = route.Id, StopId = stop.Id });
		var approval = new ChangeTransportApplicationStatusDto { Status = TransportApplicationStatus.Approved, Remarks = "QA approval" };
		(await PutAsync<TransportApplicationDto>(admin, $"/api/transport/applications/{approved.Id}/status{medium}", approval)).Status
			.ShouldBe(TransportApplicationStatus.Approved);
		_ = await PutAsync<TransportApplicationDto>(admin, $"/api/transport/applications/{approved.Id}/status{medium}", approval);

		await RunQueueAsync(factory);
		await RunQueueAsync(factory);
		using var guardian = Recipient(factory, guardianId, "Guardian");
		using var otherGuardian = Recipient(factory, otherGuardianId, "Guardian");
		using var assignedDriver = Recipient(factory, driverId, "transport-driver-test");
		using var unassignedDriver = Recipient(factory, otherDriverId, "transport-driver-test");
		var primaryNotices = (await guardian.GetFromJsonAsync<PagedResultDto<NotificationInboxItemDto>>(Inbox))!.Items;
		primaryNotices.Select(x => x.Title).ShouldBe(new[] { "Transport request approved", "Transport request rejected" }, ignoreOrder: true);
		(await otherGuardian.GetFromJsonAsync<PagedResultDto<NotificationInboxItemDto>>(Inbox))!.Items.ShouldBeEmpty();
		var driverNotices = (await assignedDriver.GetFromJsonAsync<PagedResultDto<NotificationInboxItemDto>>(Inbox))!.Items;
		driverNotices.Select(x => x.Title).ShouldBe(new[] { "Transport route assigned", "Vehicle maintenance recorded" }, ignoreOrder: true);
		(await unassignedDriver.GetFromJsonAsync<PagedResultDto<NotificationInboxItemDto>>(Inbox))!.Items.ShouldBeEmpty();
		var history = (await admin.GetFromJsonAsync<PagedResultDto<TransportNotificationHistoryItemDto>>(
			$"{Root}/history?academicYearId={factory.SeededAcademicYearId}"))!.Items;
		history.Select(x => x.EventKey).ShouldBe(new[] { Approved, Rejected, DriverAssigned, MaintenanceRecorded }, ignoreOrder: true);
		history.ShouldAllBe(x => x.DeliveryStatus == NotificationDispatchState.Delivered);

		async Task<TransportApplicationDto> NewRequestAsync() => await PostResultAsync<TransportApplicationDto>(
			admin, $"/api/transport/applications{medium}",
			new CreateUpdateTransportApplicationDto { ApplicationType = TransportApplicationType.NewEnrollment,
				MemberType = TransportMemberType.Student, StudentId = studentId, RequestedStopId = stop.Id, PickupType = "Pickup" });
	}

	private static async Task ConfigureAsync(HttpClient client, string eventKey)
	{
		using var initialized = await client.PostAsJsonAsync($"{Root}/templates/initialize-defaults", new { eventKey });
		initialized.StatusCode.ShouldBe(HttpStatusCode.OK, await initialized.Content.ReadAsStringAsync());
		var draft = (await client.GetFromJsonAsync<PagedResultDto<NotificationTemplateDto>>($"{Root}/templates?eventKey={eventKey}"))!.Items.Single();
		var input = new PreviewNotificationTemplateDraftDto(eventKey, draft.RecipientKind, draft.Channel, draft.LanguageCode, draft.Subject, draft.Body);
		using var preview = await client.PostAsJsonAsync($"{Root}/templates/preview", input);
		preview.StatusCode.ShouldBe(HttpStatusCode.OK, await preview.Content.ReadAsStringAsync());
		(await preview.Content.ReadFromJsonAsync<NotificationTemplatePreviewDto>())!.Rendered.IsSuccess.ShouldBeTrue();
		using var publish = await client.PostAsJsonAsync($"{Root}/templates/{draft.TemplateId}/publish",
			new NotificationTemplateRevisionCommandDto(draft.RevisionId, draft.ConcurrencyStamp));
		publish.StatusCode.ShouldBe(HttpStatusCode.OK, await publish.Content.ReadAsStringAsync());
		using var rule = await client.PutAsJsonAsync($"{Root}/rules/{eventKey}",
			new SaveTransportNotificationRuleDto(new AcademicNotificationScopeDto(), true, draft.TemplateId, null));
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
		await services.GetRequiredService<NotificationTenantQueueRunner>().RunAsync(20, CancellationToken.None);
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
		protected override void ConfigureWebHost(IWebHostBuilder builder)
		{
			base.ConfigureWebHost(builder);
			builder.ConfigureAppConfiguration(configuration => configuration.AddInMemoryCollection(new Dictionary<string, string?>
			{
				["App:ClientUrl"] = "https://school.example.invalid"
			}));
		}
	}
}
