using System;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Common.Responses;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Finance.Charges;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using ShikshaMitra.TenantSettings.AcademicYears;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.Transport;

public partial class TransportCoreApi_Tests
{
	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Dashboard_task_queue_matches_summary_and_applies_direction_search_paging_and_permissions()
	{
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		var yearId = Factory.SeededAcademicYearId;
		var mediumId = Factory.SeededMediumId;
		var routeId = Guid.NewGuid();
		var firstId = Guid.NewGuid();
		var nextId = Guid.NewGuid();
		var dropId = Guid.NewGuid();
		var (firstStudent, _) = await ChargeTestHelper.CreateStudentAsync(Client, Factory, assignFeeStructure: false);
		var (nextStudent, _) = await ChargeTestHelper.CreateStudentAsync(Client, Factory, assignFeeStructure: false);
		var (dropStudent, _) = await ChargeTestHelper.CreateStudentAsync(Client, Factory, assignFeeStructure: false);
		using (var serviceScope = Factory.Services.CreateScope())
		{
			var services = serviceScope.ServiceProvider;
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
			using var uow = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			var route = new TransportRoute(routeId, tenantId, mediumId, UniqueName("Tasks route"), $"T{routeId:N}"[..14],
				"Both", 1, null, null, "Start", "School", null, null, null, null);
			route.SetAcademicYear(yearId);
			await services.GetRequiredService<IRepository<TransportRoute, Guid>>().InsertAsync(route);
			var applications = services.GetRequiredService<IRepository<TransportApplication, Guid>>();
			foreach (var (id, studentId, name, direction) in new[]
			{
				(firstId, firstStudent, "Asha Tasks", "Pickup"), (nextId, nextStudent, "Neha Tasks", "Pickup"),
				(dropId, dropStudent, "Dev Tasks", "Drop")
			})
			{
				var application = new TransportApplication(id, tenantId, mediumId, TransportApplicationType.NewEnrollment,
					TransportMemberType.Student, null, studentId, null, null, direction, null, null, null, null,
					name, null, null, "Class 7", "A", null, null);
				application.SetAcademicYear(yearId);
				application.SetRequestPreferences(routeId, null, null, null, null, null, null, null);
				await applications.InsertAsync(application);
			}
			await uow.CompleteAsync();
		}

		const string url = "/api/transport/dashboard/tasks";
		var query = $"?academicYearId={yearId}&routeId={routeId}&direction=Pickup";
		var summary = (await GetAndReadAsync<Result<TransportDashboardTasksDto>>(url + query)).Data!;
		summary.Queues.ShouldNotContain(queue => queue.Id.StartsWith("snapshot-", StringComparison.Ordinal));
		var queue = summary.Queues.Single(item => item.Id == "pending-requests");
		queue.Count.ShouldBe(2);
		queue.Priority.ShouldBe("pending");
		var firstPage = (await GetAndReadAsync<Result<TransportDashboardTaskPageDto>>($"{url}/pending-requests{query}&maxResultCount=1")).Data!;
		firstPage.Queue.Count.ShouldBe(2);
		firstPage.TotalCount.ShouldBe(2);
		firstPage.Items.Length.ShouldBe(1);
		var secondPage = (await GetAndReadAsync<Result<TransportDashboardTaskPageDto>>($"{url}/pending-requests{query}&maxResultCount=1&skipCount=1")).Data!;
		secondPage.Items.Single().Id.ShouldNotBe(firstPage.Items.Single().Id);
		var filtered = (await GetAndReadAsync<Result<TransportDashboardTaskPageDto>>($"{url}/pending-requests{query}&search=Asha")).Data!;
		filtered.Queue.Count.ShouldBe(2);
		filtered.TotalCount.ShouldBe(1);
		filtered.Items.Single().Target.Id.ShouldBe(firstId);
		filtered.Items.Single().Target.Kind.ShouldBe("request");
		filtered.Items.Single().ClassName.ShouldBe("Class 7 · A");

		using var restricted = CreateClientAs(Guid.Parse(TestAuthHandler.TestUserId));
		restricted.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, ShikshaMitraSubModulePermissions.TransportDashboard);
		using var forbidden = await restricted.GetAsync($"{url}/pending-requests{query}");
		forbidden.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		using var restrictedSummary = await restricted.GetAsync(url + query);
		restrictedSummary.EnsureSuccessStatusCode();
		(await restrictedSummary.Content.ReadFromJsonAsync<Result<TransportDashboardTasksDto>>(JsonOptions))!.Data!
			.Queues.ShouldNotContain(item => item.Id == "pending-requests");
		using var invalidDirection = await Client.GetAsync($"{url}?academicYearId={yearId}&direction=Invalid");
		invalidDirection.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Dashboard_snapshot_details_match_summary_totals_and_respect_the_selected_direction()
	{
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		var yearId = Factory.SeededAcademicYearId;
		var mediumId = Factory.SeededMediumId;
		var routeId = Guid.NewGuid();
		var (pickupStudent, _) = await ChargeTestHelper.CreateStudentAsync(Client, Factory, assignFeeStructure: false);
		var (dropStudent, _) = await ChargeTestHelper.CreateStudentAsync(Client, Factory, assignFeeStructure: false);
		var setup = await GetVehicleSetupAsync(mediumId);
		var vehicle = (await CreateVehicleAsync(mediumId, setup.VehicleTypeId, setup.FuelTypeId, UniqueRegistrationNo())).Data!;
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, "SnapshotDriver");
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, employee.Id);
		var driver = (await CreateTransportStaffAsync(mediumId, employee.Id, TransportStaffRole.Driver, "DL-SNAPSHOT-001")).Data!;
		var pickupMemberId = Guid.NewGuid();
		DateOnly date;
		using (var serviceScope = Factory.Services.CreateScope())
		{
			var services = serviceScope.ServiceProvider;
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
			using var uow = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			var year = await services.GetRequiredService<IRepository<AcademicYear, Guid>>().GetAsync(yearId);
			date = DateOnly.FromDateTime(year.StartDate);
			var from = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
			var route = new TransportRoute(routeId, tenantId, mediumId, UniqueName("Snapshot route"), $"S{routeId:N}"[..14],
				"Both", 1, null, null, "Start", "School", null, null, null, null);
			route.SetAcademicYear(yearId);
			await services.GetRequiredService<IRepository<TransportRoute, Guid>>().InsertAsync(route);
			var trip = new TransportScheduledTrip(Guid.NewGuid(), tenantId, mediumId, routeId, "Pickup", "Pickup",
				[0, 1, 2, 3, 4, 5, 6], new(7, 0), new(8, 0), 10, vehicle.Id, driver.Id, null, false);
			trip.SetAcademicYear(yearId);
			trip.Publish(from.AddDays(-1));
			await services.GetRequiredService<IRepository<TransportScheduledTrip, Guid>>().InsertAsync(trip);
			var stopId = Guid.NewGuid();
			foreach (var (studentId, memberId, name, pickup) in new[]
			{
				(pickupStudent, pickupMemberId, "Asha Snapshot", true), (dropStudent, Guid.NewGuid(), "Dev Snapshot", false)
			})
			{
				var member = new TransportMember(memberId, tenantId, mediumId, TransportMemberType.Student, studentId, null,
					name, null, null, "Class 7", "A", null, null, null);
				member.SetAcademicYear(yearId);
				await services.GetRequiredService<IRepository<TransportMember, Guid>>().InsertAsync(member);
				var assignment = new TransportMemberRouteAssignment(Guid.NewGuid(), tenantId, mediumId, member.Id,
					routeId, stopId, null, from, null, null);
				assignment.SetAcademicYear(yearId);
				assignment.RecordServiceStops(pickup ? stopId : null, pickup ? null : stopId, null);
				await services.GetRequiredService<IRepository<TransportMemberRouteAssignment, Guid>>().InsertAsync(assignment);
			}
			await uow.CompleteAsync();
		}

		const string url = "/api/transport/dashboard/tasks";
		var query = $"?academicYearId={yearId}&date={date:yyyy-MM-dd}&routeId={routeId}&direction=Pickup";
		var overview = (await GetAndReadAsync<Result<TransportDashboardOverviewDto>>("/api/transport/dashboard/today" + query)).Data!;
		var memberRows = (await GetAndReadAsync<Result<TransportDashboardTaskPageDto>>($"{url}/snapshot-members{query}")).Data!;
		memberRows.Queue.Count.ShouldBe(overview.Totals.Members);
		memberRows.TotalCount.ShouldBe(1);
		memberRows.Items.Single().Target.Id.ShouldBe(pickupMemberId);
		var staffRows = (await GetAndReadAsync<Result<TransportDashboardTaskPageDto>>($"{url}/snapshot-staff{query}")).Data!;
		staffRows.TotalCount.ShouldBe(overview.Totals.Staff);
		staffRows.Items.Single().Target.Id.ShouldBe(driver.Id);
		var vehicleRows = (await GetAndReadAsync<Result<TransportDashboardTaskPageDto>>($"{url}/snapshot-vehicles{query}")).Data!;
		vehicleRows.TotalCount.ShouldBe(overview.Totals.Vehicles);
		vehicleRows.Items.Single().Target.Id.ShouldBe(vehicle.Id);
		var routeRows = (await GetAndReadAsync<Result<TransportDashboardTaskPageDto>>($"{url}/snapshot-routes{query}")).Data!;
		routeRows.TotalCount.ShouldBe(overview.Totals.Routes);
		routeRows.Items.Single().Target.Id.ShouldBe(routeId);
		var search = (await GetAndReadAsync<Result<TransportDashboardTaskPageDto>>($"{url}/snapshot-members{query}&search=Dev")).Data!;
		search.Queue.Count.ShouldBe(1);
		search.TotalCount.ShouldBe(0);
		var wrongDirection = query.Replace("direction=Pickup", "direction=Drop", StringComparison.Ordinal);
		var dropRows = (await GetAndReadAsync<Result<TransportDashboardTaskPageDto>>($"{url}/snapshot-routes{wrongDirection}")).Data!;
		dropRows.TotalCount.ShouldBe(0); // The published pickup timing takes precedence over the legacy Both label.
		using var restricted = CreateClientAs(Guid.Parse(TestAuthHandler.TestUserId));
		restricted.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, ShikshaMitraSubModulePermissions.TransportDashboard);
		using var denied = await restricted.GetAsync($"{url}/snapshot-members{query}");
		denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
	}
}
