using System;
using System.Linq;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Common.Responses;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using ShikshaMitra.Students;
using ShikshaMitra.Students.StudentEnrollments;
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
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Phase2_Dashboard_Today_and_Analytics_scope_the_selected_route_direction_and_date()
	{
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		var yearId = Factory.SeededAcademicYearId;
		var mediumId = Factory.SeededMediumId;
		var routeId = Guid.NewGuid();
		var otherRouteId = Guid.NewGuid();
		var pickupId = Guid.NewGuid();
		var dropId = Guid.NewGuid();
		var movedYearId = await CreateOtherTransportYearAsync();
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, "DashboardPhase2Driver");
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, employee.Id);
		var driverId = Guid.NewGuid();
		var vehicleId = Guid.NewGuid();
		DateOnly date;
		using (var serviceScope = Factory.Services.CreateScope())
		{
			var services = serviceScope.ServiceProvider;
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
			using var uow = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			var year = await services.GetRequiredService<IRepository<AcademicYear, Guid>>().GetAsync(yearId);
			date = DateOnly.FromDateTime(year.StartDate);
			var routes = services.GetRequiredService<IRepository<TransportRoute, Guid>>();
			var trips = services.GetRequiredService<IRepository<TransportScheduledTrip, Guid>>();
			var driver = new TransportStaff(driverId, tenantId, mediumId, employee.Id, TransportStaffRole.Driver, null, null, null, null);
			driver.SetAcademicYear(yearId);
			await services.GetRequiredService<IRepository<TransportStaff, Guid>>().InsertAsync(driver);
			var type = new TransportVehicleType(Guid.NewGuid(), tenantId, mediumId, UniqueName("Dashboard bus"), null, null);
			type.SetAcademicYear(yearId);
			await services.GetRequiredService<IRepository<TransportVehicleType, Guid>>().InsertAsync(type);
			var fuel = new TransportFuelType(Guid.NewGuid(), tenantId, mediumId, UniqueName("Dashboard fuel"), null);
			fuel.SetAcademicYear(yearId);
			await services.GetRequiredService<IRepository<TransportFuelType, Guid>>().InsertAsync(fuel);
			var registration = UniqueRegistrationNo();
			var vehicle = new TransportVehicle(vehicleId, tenantId, mediumId, registration, registration, null, type.Id, "Test", "Bus", "2025", 10,
				"White", null, "School", fuel.Id, false, null);
			vehicle.SetAcademicYear(yearId);
			await services.GetRequiredService<IRepository<TransportVehicle, Guid>>().InsertAsync(vehicle);
			var compliance = new TransportVehicleCompliance(Guid.NewGuid(), tenantId, mediumId, vehicleId);
			compliance.SetAcademicYear(yearId);
			var serviceDay = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
			compliance.UpdateDetails("Test insurer", "POL", null, serviceDay.AddDays(-1), null, "PUC", null, serviceDay,
				"FIT", null, serviceDay.AddDays(31), null, null);
			await services.GetRequiredService<IRepository<TransportVehicleCompliance, Guid>>().InsertAsync(compliance);
			foreach (var id in new[] { routeId, otherRouteId })
			{
				var route = new TransportRoute(id, tenantId, mediumId, UniqueName("Dashboard phase 2 route"),
					$"D{id:N}"[..14], "Both", 1, null, null, "Start", "School", null, null, null, null);
				route.SetAcademicYear(yearId);
				await routes.InsertAsync(route);
			}
			foreach (var (id, route, direction, capacity) in new[]
			{
				(pickupId, routeId, "Pickup", 10), (dropId, routeId, "Drop", 15), (Guid.NewGuid(), otherRouteId, "Pickup", 20)
			})
			{
				var trip = new TransportScheduledTrip(id, tenantId, mediumId, route, direction, direction,
					[0, 1, 2, 3, 4, 5, 6], new(7, 0), new(8, 0), capacity,
					id == pickupId ? vehicleId : null, id == pickupId ? driverId : null, null, false);
				trip.SetAcademicYear(yearId);
				trip.Publish(date.AddDays(-1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
				await trips.InsertAsync(trip);
			}
			// This student's current placement moved to another year, but historical enrollment and transport assignment remain.
			var movedYear = await services.GetRequiredService<IRepository<AcademicYear, Guid>>().GetAsync(movedYearId);
			var board = await services.GetRequiredService<EducationBoardManager>().CreateAsync(movedYearId, EducationBoardType.CBSE,
				movedYear.StartDate, movedYear.EndDate);
			await services.GetRequiredService<IRepository<EducationBoard, Guid>>().InsertAsync(board, autoSave: true);
			var medium = await services.GetRequiredService<EducationMediumManager>().CreateAsync(board.Id, UniqueName("Later medium"));
			await services.GetRequiredService<IRepository<EducationMedium, Guid>>().InsertAsync(medium, autoSave: true);
			var stage = await services.GetRequiredService<EducationMediumStageManager>().CreateAsync(medium.Id, "Primary");
			await services.GetRequiredService<IRepository<EducationMediumStage, Guid>>().InsertAsync(stage, autoSave: true);
			var historicalStudent = new Student(Guid.NewGuid(), tenantId, "Historical", null, "Rider", movedYearId, board.Id, medium.Id, stage.Id,
				status: StudentLifeCycleStatusEnum.Admission);
			await services.GetRequiredService<IRepository<Student, Guid>>().InsertAsync(historicalStudent);
			var start = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
			var end = date.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
			var enrollment = StudentEnrollment.Create(Guid.NewGuid(), tenantId, historicalStudent.Id, yearId, Factory.SeededStandardId,
				Factory.SeededDivisionId, admissionEffectiveDate: start);
			enrollment.Deactivate(end);
			await services.GetRequiredService<IRepository<StudentEnrollment, Guid>>().InsertAsync(enrollment);
			var stop = new TransportStop(Guid.NewGuid(), tenantId, mediumId, UniqueName("Previous stop"), "Gate", null, null, 1m, null, null, null, null);
			stop.SetAcademicYear(yearId);
			await services.GetRequiredService<IRepository<TransportStop, Guid>>().InsertAsync(stop);
			await services.GetRequiredService<IRepository<TransportScheduledTripStop, Guid>>().InsertAsync(new TransportScheduledTripStop(
				Guid.NewGuid(), tenantId, pickupId, stop.Id, 1, null, null));
			var member = new TransportMember(Guid.NewGuid(), tenantId, mediumId, TransportMemberType.Student, historicalStudent.Id, null,
				"Historical Rider", null, null, "Class 7", "A", null, null, null);
			member.SetAcademicYear(yearId);
			member.Activate(routeId, stop.Id, start, null);
			member.Deactivate(end, null);
			await services.GetRequiredService<IRepository<TransportMember, Guid>>().InsertAsync(member);
			var assignment = new TransportMemberRouteAssignment(Guid.NewGuid(), tenantId, mediumId, member.Id, routeId, stop.Id, null, start, null, null);
			assignment.SetAcademicYear(yearId);
			assignment.RecordServiceStops(stop.Id, null, null);
			assignment.Close(end, null);
			await services.GetRequiredService<IRepository<TransportMemberRouteAssignment, Guid>>().InsertAsync(assignment);
			await uow.CompleteAsync();
		}

		var scope = $"?academicYearId={yearId}&routeId={routeId}&direction=Pickup";
		var today = (await GetAndReadAsync<Result<TransportDashboardOverviewDto>>($"/api/transport/dashboard/today{scope}&date={date:yyyy-MM-dd}")).Data!;
		today.ServiceDate.ShouldBe(date);
		today.SnapshotDate.ShouldBe(date);
		today.Operations.Select(row => row.ScheduledTripId).ShouldBe([pickupId]);
		today.Totals.StudentMembers.ShouldBe(1);
		today.Operations.Single().DriverAssigned.ShouldBe(true);
		today.Operations.Single().VehicleAssigned.ShouldBe(true);
		today.Operations.Single().HasAssignmentGap.ShouldBeFalse();
		today.RouteOptions!.ShouldContain(row => row.Id == routeId);
		today.RouteOptions!.ShouldContain(row => row.Id == otherRouteId);
		today.RouteCapacity.ShouldBeEmpty();
		today.RecentActivity.ShouldNotBeNull();
		today.Attention.ShouldBeNull();
		today.Reminders.Single(row => row.EntityId == vehicleId).Description.ShouldBe("PUC expiry");
		today.Reminders.Single(row => row.EntityId == vehicleId).DueDate.ShouldBe(date);

		var analytics = (await GetAndReadAsync<Result<TransportDashboardOverviewDto>>($"/api/transport/dashboard/analytics{scope}&from={date:yyyy-MM-dd}&to={date:yyyy-MM-dd}")).Data!;
		analytics.From.ShouldBe(date);
		analytics.To.ShouldBe(date);
		analytics.Operations.ShouldBeEmpty();
		analytics.Attention.ShouldBeNull();
		analytics.RouteCapacity.Single().RouteId.ShouldBe(routeId);
		analytics.RouteCapacity.Single().Capacity.ShouldBe(10);
		analytics.RouteCapacity.Single().DropOccupiedSeats.ShouldBeNull();
		analytics.RouteOptions!.ShouldContain(row => row.Id == otherRouteId);
		analytics.MembershipGrowth!.Single().Members.ShouldBe(1);

		using var restricted = CreateClientAs(Guid.Parse(TestAuthHandler.TestUserId));
		restricted.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, ShikshaMitraSubModulePermissions.TransportDashboard);
		using var restrictedResponse = await restricted.GetAsync($"/api/transport/dashboard/today{scope}&date={date:yyyy-MM-dd}");
		restrictedResponse.EnsureSuccessStatusCode();
		var restrictedToday = (await restrictedResponse.Content.ReadFromJsonAsync<Result<TransportDashboardOverviewDto>>(JsonOptions))!.Data!;
		restrictedToday.Totals.Vehicles.ShouldBe(1);
		var restrictedOperation = restrictedToday.Operations.Single();
		restrictedOperation.Driver.ShouldBeNull();
		restrictedOperation.Vehicle.ShouldBeNull();
		restrictedOperation.DriverAssigned.ShouldBe(true);
		restrictedOperation.VehicleAssigned.ShouldBe(true);
		restrictedOperation.HasAssignmentGap.ShouldBeFalse();
		restrictedToday.AttendanceAvailable.ShouldBeFalse();

		using var invalidDirection = await Client.GetAsync($"/api/transport/dashboard/today?academicYearId={yearId}&direction=Invalid");
		invalidDirection.IsSuccessStatusCode.ShouldBeFalse();
		using var invalidRoute = await Client.GetAsync($"/api/transport/dashboard/today?academicYearId={yearId}&routeId={Guid.NewGuid()}");
		invalidRoute.IsSuccessStatusCode.ShouldBeFalse();
	}
}
