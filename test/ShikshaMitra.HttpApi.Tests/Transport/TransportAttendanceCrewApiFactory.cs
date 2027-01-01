using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ShikshaMitra.Common;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.Security.Permissions;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.TenantSettings.AcademicSetups;
using ShikshaMitra.TenantSettings.AcademicSetups.EducationBoards;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.EducationMediums;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.Data;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.MultiTenancy;
using Volo.Abp.PermissionManagement;
using Volo.Abp.TenantManagement;
using Volo.Abp.Uow;
using Attendance = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Transport.Attendance;

namespace ShikshaMitra.Transport;

public class TransportAttendanceCrewApiFactory : ShikshaMitraApiTestFactory
{
	protected override bool InitializeTestData => false;
	public sealed record Actor(Guid UserId, string Role, Guid? StaffId);
	public sealed record School(Guid Tenant, Guid Year, Guid Trip, Guid OtherTrip, Guid Stop, Guid Rider,
		Actor Driver, Actor Conductor, Actor Replacement, Actor Office);

	protected override void ConfigureWebHost(IWebHostBuilder builder)
	{
		base.ConfigureWebHost(builder);
		builder.ConfigureTestServices(services =>
		{
			services.RemoveAll<IPermissionChecker>();
			services.AddTransient<IPermissionChecker, ShikshaMitraPermissionChecker>();
		});
	}

	public async Task InSchoolAsync(Guid? tenantId, Func<IServiceProvider, Task> work)
	{
		using var scope = Services.CreateScope();
		using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenantId);
		using var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: true);
		await work(scope.ServiceProvider);
		await unit.CompleteAsync();
	}

	public async Task<School> CreateSchoolAsync()
	{
		Guid tenantId = default;
		await InSchoolAsync(null, async services =>
		{
			var tenant = await services.GetRequiredService<TenantManager>().CreateAsync($"Bus-{Guid.NewGuid():N}");
			await services.GetRequiredService<ITenantRepository>().InsertAsync(tenant, true);
			tenantId = tenant.Id;
		});

		School school = null!;
		await InSchoolAsync(tenantId, async services =>
		{
			var today = DateTime.UtcNow.Date;
			var year = await services.GetRequiredService<AcademicYearManager>().CreateAsync("Attendance year", today.AddMonths(-1), today.AddMonths(2));
			await services.GetRequiredService<IRepository<AcademicYear, Guid>>().InsertAsync(year, true);
			var board = await services.GetRequiredService<EducationBoardManager>().CreateAsync(year.Id, EducationBoardType.CBSE, year.StartDate, year.EndDate);
			await services.GetRequiredService<IRepository<EducationBoard, Guid>>().InsertAsync(board, true);
			var medium = await services.GetRequiredService<EducationMediumManager>().CreateAsync(board.Id, "English");
			await services.GetRequiredService<IRepository<EducationMedium, Guid>>().InsertAsync(medium, true);

			async Task<Actor> ActorAsync(string name, TransportStaffRole? staffRole, bool write, int number)
			{
				var role = new IdentityRole(Guid.NewGuid(), name, tenantId);
				role.SetProperty(EmployeeRoleAudience.ExtraPropertyName, EmployeeRoleAudience.Employee);
				role.SetProperty(EmployeeGroupAudience.ExtraPropertyName, EmployeeGroupAudience.NonTeaching);
				role.SetProperty(EmployeeOnboardingRoleAssignment.ExtraPropertyName, true);
				await services.GetRequiredService<IIdentityRoleRepository>().InsertAsync(role, true);
				var user = new IdentityUser(Guid.NewGuid(), $"staff-{number}", $"staff-{number}@example.invalid", tenantId);
				user.AddRole(role.Id);
				await services.GetRequiredService<IIdentityUserRepository>().InsertAsync(user, true);
				if (staffRole is null)
				{
					await GrantAsync();
					await services.GetRequiredService<IRepository<UserScopeAssignment, Guid>>().InsertAsync(
						new UserScopeAssignment(Guid.NewGuid(), tenantId, userId: user.Id, academicYearId: year.Id), true);
					return new(user.Id, name, null);
				}
				var date = DateOnly.FromDateTime(today);
				var employee = await services.GetRequiredService<EmployeeManager>().CreateEmployeeAsync(user.Id, role.Id,
					"Bus", name, null, "Staff", EmployeeStatusType.Active, date.AddYears(-30), email: user.Email,
					panNo: $"ABCDE{number:0000}F", adharNo: $"00000000{number:0000}", dateOfJoining: date.AddYears(-1),
					employeeGroup: EmployeeGroupType.NonTeaching);
				await services.GetRequiredService<IEmployeeRepository>().InsertAsync(employee, true);
				// Staff are added without a signed-in user, who could not delegate a role that already carries grants.
				await GrantAsync();
				if (number == 1)
				{
					// A linked login may differ from the employee primary key in existing school data.
					user = new IdentityUser(Guid.NewGuid(), "linked-driver", "linked-driver@example.invalid", tenantId);
					user.AddRole(role.Id);
					await services.GetRequiredService<IIdentityUserRepository>().InsertAsync(user, true);
					var db = await services.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
					db.Entry(employee).Property(row => row.UserId).CurrentValue = user.Id;
					await db.SaveChangesAsync();
				}
				var staff = new TransportStaff(Guid.NewGuid(), tenantId, medium.Id, employee.Id, staffRole.Value,
					null, null, null, null);
				staff.SetAcademicYear(year.Id);
				await services.GetRequiredService<IRepository<TransportStaff, Guid>>().InsertAsync(staff, true);
				return new(user.Id, name, staff.Id);

				async Task GrantAsync()
				{
					var grants = services.GetRequiredService<IPermissionGrantRepository>();
					await grants.InsertAsync(new PermissionGrant(Guid.NewGuid(), Attendance.View, "R", name, tenantId), true);
					if (write)
						await grants.InsertAsync(new PermissionGrant(Guid.NewGuid(), Attendance.Add, "R", name, tenantId), true);
				}
			}

			var driver = await ActorAsync("Driver", TransportStaffRole.Driver, true, 1);
			var conductor = await ActorAsync("Conductor", TransportStaffRole.Conductor, false, 2);
			var replacement = await ActorAsync("Relief", TransportStaffRole.Driver, true, 3);
			var office = await ActorAsync("Office", null, false, 4);
			var route = new TransportRoute(Guid.NewGuid(), tenantId, medium.Id, "Campus", "R1", "Pickup", 1m,
				null, null, "Market", "School", null, null, null, null);
			route.SetAcademicYear(year.Id);
			await services.GetRequiredService<IRepository<TransportRoute, Guid>>().InsertAsync(route, true);
			var stop = new TransportStop(Guid.NewGuid(), tenantId, medium.Id, "Market", "East", null, null, 1m, null, null, null, null);
			stop.SetAcademicYear(year.Id);
			await services.GetRequiredService<IRepository<TransportStop, Guid>>().InsertAsync(stop, true);
			var vehicle = new TransportVehicle(Guid.NewGuid(), tenantId, medium.Id, "GJ1234", "01", "Bus", Guid.NewGuid(),
				"Company", "Model", "2020", 10, "Yellow", null, "School", Guid.NewGuid(), false, null);
			vehicle.SetAcademicYear(year.Id);
			await services.GetRequiredService<IRepository<TransportVehicle, Guid>>().InsertAsync(vehicle, true);

			async Task<Guid> TripAsync(string name, int start, Guid? driverId, Guid? conductorId)
			{
				var trip = new TransportScheduledTrip(Guid.NewGuid(), tenantId, medium.Id, route.Id, name, "Pickup",
					[0, 1, 2, 3, 4, 5, 6], new(start, 0), new(start + 1, 0), 10, vehicle.Id, driverId, conductorId, false);
				trip.SetAcademicYear(year.Id);
				trip.Publish(DateTime.UtcNow);
				await services.GetRequiredService<IRepository<TransportScheduledTrip, Guid>>().InsertAsync(trip, true);
				await services.GetRequiredService<IRepository<TransportScheduledTripStop, Guid>>().InsertAsync(
					new TransportScheduledTripStop(Guid.NewGuid(), tenantId, trip.Id, stop.Id, 1, null, null), true);
				return trip.Id;
			}

			var assigned = await TripAsync("Early", 7, driver.StaffId, conductor.StaffId);
			var other = await TripAsync("Late", 9, null, null);
			var rider = new TransportMember(Guid.NewGuid(), tenantId, medium.Id, TransportMemberType.Student,
				Guid.NewGuid(), null, "Test rider", "QA-GR-001", null, null, null, null, null, null);
			rider.SetAcademicYear(year.Id);
			await services.GetRequiredService<IRepository<TransportMember, Guid>>().InsertAsync(rider, true);
			var assignment = new TransportMemberRouteAssignment(Guid.NewGuid(), tenantId, medium.Id, rider.Id, route.Id,
				stop.Id, null, today.AddDays(-3), null, null);
			assignment.SetAcademicYear(year.Id);
			assignment.RecordServiceStops(stop.Id, null, null);
			await services.GetRequiredService<IRepository<TransportMemberRouteAssignment, Guid>>().InsertAsync(assignment, true);
			school = new(tenantId, year.Id, assigned, other, stop.Id, rider.Id, driver, conductor, replacement, office);
		});
		return school;
	}
}
