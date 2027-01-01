using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Common.Responses;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Security.Permissions;
using ShikshaMitra.TenantSettings.AcademicSetups;
using ShikshaMitra.TenantSettings.AcademicYears;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.PermissionManagement;
using Xunit;
using Attendance = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Transport.Attendance;
using Actor = ShikshaMitra.Transport.TransportAttendanceCrewApiFactory.Actor;
using School = ShikshaMitra.Transport.TransportAttendanceCrewApiFactory.School;

namespace ShikshaMitra.Transport;

[TestModule(TestTraits.Modules.Transport)]
public class TransportAttendanceCrewApi_Tests(TransportAttendanceCrewApiFactory factory)
	: ShikshaMitraApiTestBase(factory), IClassFixture<TransportAttendanceCrewApiFactory>
{
	private const string Root = "/api/transport/attendance";
	private const string OfficeScope = Attendance.OfficeScopeView;

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task First_mark_starts_the_assigned_run_atomically()
	{
		var school = await factory.CreateSchoolAsync();
		using var driver = As(school, school.Driver);
		using var conductor = As(school, school.Conductor);
		var query = $"?academicYearId={school.Year}";
		var assigned = $"{Root}/{school.Trip}";
		var scheduled = await Read<TransportAttendanceDetailDto>(await driver.GetAsync(assigned + query));
		scheduled.Trip.Status.ShouldBe("Scheduled");
		scheduled.Version.ShouldBeNull();
		scheduled.Riders.Single().MemberCode.ShouldBe("QA-GR-001");

		var mark = new MarkTransportAttendanceDto
		{
			MemberId = school.Rider, StopId = school.Stop, Action = TransportAttendanceActions.DropOff
		};
		using var invalid = await driver.PutAsJsonAsync(assigned + "/mark" + query, mark);
		invalid.IsSuccessStatusCode.ShouldBeFalse();
		foreach (var retiredAction in new[] { "Flag", "ClearFlag" })
		{
			mark.Action = retiredAction;
			mark.Reason = "Legacy client review";
			using var retired = await driver.PutAsJsonAsync(assigned + "/mark" + query, mark);
			retired.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		}
		(await Read<TransportAttendanceDetailDto>(await driver.GetAsync(assigned + query))).Trip.Status.ShouldBe("Scheduled");

		mark.Action = TransportAttendanceActions.DidNotRide;
		mark.Reason = "Absent";
		await Denied(await conductor.PutAsJsonAsync(assigned + "/mark" + query, mark));
		await Denied(await driver.PutAsJsonAsync($"{Root}/{school.OtherTrip}/mark{query}", mark));
		var marked = await Read<TransportAttendanceDetailDto>(await driver.PutAsJsonAsync(assigned + "/mark" + query, mark));
		marked.Trip.Status.ShouldBe("InProgress");
		marked.Version.ShouldNotBeNullOrWhiteSpace();
		marked.Riders.Single().DidNotRideReason.ShouldBe("Absent");
		marked.Riders.Single().MemberCode.ShouldBe("QA-GR-001");
		using var stale = await driver.PutAsJsonAsync(assigned + "/mark" + query, mark);
		stale.StatusCode.ShouldBe(HttpStatusCode.Conflict);
		var close = new CloseTransportAttendanceDto { Version = marked.Version, BusChecked = true };
		var completed = await Read<TransportAttendanceDetailDto>(await driver.PostAsJsonAsync(assigned + "/close" + query, close));
		completed.Trip.Status.ShouldBe("Completed");
		completed.Riders.Single().MemberCode.ShouldBe("QA-GR-001");
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Attendance_crew_can_work_only_their_assigned_run()
	{
		var school = await factory.CreateSchoolAsync();
		using var driver = As(school, school.Driver);
		using var conductor = As(school, school.Conductor);
		using var relief = As(school, school.Replacement);
		using var office = As(school, school.Office);
		var query = $"?academicYearId={school.Year}";
		var day = Root + query;
		var assigned = $"{Root}/{school.Trip}";
		var other = $"{Root}/{school.OtherTrip}";

		using var unknown = As(school, school.Driver with { UserId = Guid.NewGuid() });
		await Denied(await unknown.GetAsync($"{Root}/years"));
		await Denied(await unknown.GetAsync(assigned + query));
		using var foreign = As(school, school.Driver);
		foreign.DefaultRequestHeaders.Remove(TestAuthHandler.TestTenantIdHeader);
		foreign.DefaultRequestHeaders.Add(TestAuthHandler.TestTenantIdHeader, Guid.NewGuid().ToString());
		await Denied(await foreign.GetAsync(assigned + query));
		(await Read<Guid[]>(await driver.GetAsync($"{Root}/years"))).ShouldBe([school.Year]);
		(await Read<Guid[]>(await office.GetAsync($"{Root}/years"))).ShouldBe([school.Year]);
		(await DayTrips(driver, day)).ShouldBe([school.Trip]);
		(await DayTrips(conductor, day)).ShouldBe([school.Trip]);
		(await DayTrips(relief, day)).ShouldBeEmpty();
		(await DayTrips(office, day)).Order().ShouldBe(new[] { school.Trip, school.OtherTrip }.Order());
		(await Read<TransportAttendanceDetailDto>(await conductor.GetAsync(assigned + query))).Riders.Single().MemberId.ShouldBe(school.Rider);
		await Denied(await driver.GetAsync(other + query));
		await Denied(await driver.PostAsync(other + "/start" + query, null));
		await Denied(await driver.PutAsJsonAsync(other + "/mark" + query, new MarkTransportAttendanceDto
		{
			MemberId = school.Rider, StopId = school.Stop, Action = TransportAttendanceActions.Board
		}));
		await Denied(await driver.PostAsJsonAsync(other + "/close" + query, new CloseTransportAttendanceDto { BusChecked = true }));
		(await Read<TransportAttendanceDetailDto>(await office.GetAsync(other + query))).Version.ShouldBeNull();
		await Denied(await conductor.PostAsync(assigned + "/start" + query, null));

		await factory.InSchoolAsync(school.Tenant, services => services.GetRequiredService<IUserPermissionDenyStore>()
			.SetDeniedAsync(school.Driver.UserId, Attendance.Add, true));
		using (var deniedStart = await driver.PostAsync(assigned + "/start" + query, null))
			deniedStart.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		(await Read<TransportAttendanceDetailDto>(await driver.GetAsync(assigned + query))).Version.ShouldBeNull();
		await factory.InSchoolAsync(school.Tenant, services => services.GetRequiredService<IUserPermissionDenyStore>()
			.SetDeniedAsync(school.Driver.UserId, Attendance.Add, false));
		var run = await Read<TransportAttendanceDetailDto>(await driver.PostAsync(assigned + "/start" + query, null));
		var mark = new MarkTransportAttendanceDto { Version = run.Version!, MemberId = school.Rider, StopId = school.Stop,
			Action = TransportAttendanceActions.DidNotRide, Reason = "Parent collected" };
		var close = new CloseTransportAttendanceDto { Version = run.Version!, BusChecked = true };
		await Denied(await conductor.PutAsJsonAsync(assigned + "/mark" + query, mark));
		await Denied(await conductor.PostAsJsonAsync(assigned + "/close" + query, close));
		await Denied(await relief.GetAsync(assigned + query));
		await Denied(await relief.PostAsync(assigned + "/start" + query, null));
		await Denied(await relief.PutAsJsonAsync(assigned + "/mark" + query, mark));
		await Denied(await relief.PostAsJsonAsync(assigned + "/close" + query, close));
		var marked = await Read<TransportAttendanceDetailDto>(await driver.PutAsJsonAsync(assigned + "/mark" + query, mark));
		marked.Riders.Single().DidNotRideReason.ShouldBe(mark.Reason);
		close.Version = marked.Version!;
		var closed = await Read<TransportAttendanceDetailDto>(await driver.PostAsJsonAsync(assigned + "/close" + query, close));
		closed.Trip.Status.ShouldBe("Completed");
		await factory.InSchoolAsync(school.Tenant, async services =>
		{
			var trips = services.GetRequiredService<IRepository<TransportScheduledTrip, Guid>>();
			var trip = await trips.GetAsync(school.Trip);
			trip.UpdateSchedule(trip.Name, trip.Direction, trip.OperatingDays, trip.StartTime, trip.EndTime, trip.SeatCapacity,
				trip.VehicleId, school.Replacement.StaffId, trip.AttendantStaffId, false);
			await trips.UpdateAsync(trip, true);
		});
		(await DayTrips(relief, day)).ShouldBeEmpty();
		await Denied(await relief.GetAsync(assigned + query));
		(await Read<TransportAttendanceDetailDto>(await driver.GetAsync(assigned + query))).Trip.Status.ShouldBe("Completed");
		await SetRoleGrant(school, school.Driver, Attendance.View, false);
		await Denied(await driver.GetAsync(day));
		await Denied(await driver.GetAsync($"{Root}/years"));
		await Denied(await driver.GetAsync(assigned + query));
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Attendance_crew_replacement_and_office_scope_are_checked_on_each_request()
	{
		var school = await factory.CreateSchoolAsync();
		using var driver = As(school, school.Driver);
		using var relief = As(school, school.Replacement);
		using var office = As(school, school.Office);
		var query = $"?academicYearId={school.Year}";
		var day = Root + query;
		var assigned = $"{Root}/{school.Trip}";
		var today = (await Read<TransportAttendanceDayDto>(await office.GetAsync(day))).Today;
		var prior = today.AddDays(-1);
		var priorQuery = $"{query}&date={prior:yyyy-MM-dd}";
		var open = await Read<TransportAttendanceDetailDto>(await driver.PostAsync(assigned + "/start" + query, null));

		await factory.InSchoolAsync(school.Tenant, async services =>
		{
			var trips = services.GetRequiredService<IRepository<TransportScheduledTrip, Guid>>();
			var trip = await trips.GetAsync(school.Trip);
			var historic = new TransportAttendanceRun(Guid.NewGuid(), school.Tenant, school.Year, trip,
				prior, open.Trip.RouteName, open.Trip.Vehicle, open.Stops, open.Riders, school.Driver.UserId, DateTimeOffset.UtcNow.AddDays(-1));
			historic.SetCrew(school.Driver.UserId, school.Conductor.UserId);
			await services.GetRequiredService<IRepository<TransportAttendanceRun, Guid>>().InsertAsync(historic, true);
			trip.UpdateSchedule(trip.Name, trip.Direction, trip.OperatingDays, trip.StartTime, trip.EndTime, trip.SeatCapacity,
				trip.VehicleId, school.Replacement.StaffId, trip.AttendantStaffId, false);
			await trips.UpdateAsync(trip, true);
		});

		(await DayTrips(driver, day)).ShouldBeEmpty();
		await Denied(await driver.GetAsync(assigned + query));
		var mark = new MarkTransportAttendanceDto { Version = open.Version!, MemberId = school.Rider, StopId = school.Stop,
			Action = TransportAttendanceActions.DidNotRide, Reason = "Absent" };
		await Denied(await driver.PutAsJsonAsync(assigned + "/mark" + query, mark));
		(await DayTrips(relief, day)).ShouldBe([school.Trip]);
		var changed = await Read<TransportAttendanceDetailDto>(await relief.PutAsJsonAsync(assigned + "/mark" + query, mark));
		changed.Riders.Single().DidNotRideReason.ShouldBe("Absent");
		(await DayTrips(relief, Root + priorQuery)).ShouldBeEmpty();
		await Denied(await relief.GetAsync(assigned + priorQuery));
		(await DayTrips(office, Root + priorQuery)).ShouldBe([school.Trip]);
		(await DayTrips(driver, Root + priorQuery)).ShouldBe([school.Trip]);

		await SetRoleGrant(school, school.Replacement, OfficeScope, true);
		(await DayTrips(relief, day)).ShouldBe([school.Trip]);
		await factory.InSchoolAsync(school.Tenant, async services =>
			await services.GetRequiredService<IRepository<UserScopeAssignment, Guid>>().InsertAsync(
				new UserScopeAssignment(Guid.NewGuid(), school.Tenant, userId: school.Replacement.UserId, academicYearId: school.Year), true));
		(await DayTrips(relief, day)).Length.ShouldBe(2);
		Guid nextYear = default;
		await factory.InSchoolAsync(school.Tenant, async services =>
		{
			var start = DateTime.UtcNow.Date.AddYears(1);
			var year = await services.GetRequiredService<AcademicYearManager>().CreateAsync("Next school year", start, start.AddMonths(9));
			await services.GetRequiredService<IRepository<AcademicYear, Guid>>().InsertAsync(year, true);
			nextYear = year.Id;
			await services.GetRequiredService<IRepository<UserScopeAssignment, Guid>>().InsertAsync(
				new UserScopeAssignment(Guid.NewGuid(), school.Tenant, userId: school.Replacement.UserId, academicYearId: year.Id), true);
		});
		(await Read<Guid[]>(await relief.GetAsync($"{Root}/years"))).ShouldBe([nextYear, school.Year]);
		(await Read<Guid[]>(await office.GetAsync($"{Root}/years"))).ShouldBe([school.Year]);
		await SetRoleGrant(school, school.Replacement, OfficeScope, false);
		(await Read<Guid[]>(await relief.GetAsync($"{Root}/years"))).ShouldBe([school.Year]);
		(await DayTrips(relief, day)).ShouldBe([school.Trip]);

		await factory.InSchoolAsync(school.Tenant, async services =>
		{
			var staff = services.GetRequiredService<IRepository<TransportStaff, Guid>>();
			var profile = await staff.GetAsync(school.Replacement.StaffId!.Value);
			profile.ChangeStatus(TransportStaffStatus.Inactive, null);
			await staff.UpdateAsync(profile, true);
		});
		(await Read<Guid[]>(await relief.GetAsync($"{Root}/years"))).ShouldBeEmpty();
		await Denied(await relief.GetAsync(assigned + query));
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Attendance_crew_checks_the_role_for_each_slot_and_protects_legacy_history()
	{
		var school = await factory.CreateSchoolAsync();
		using var driver = As(school, school.Driver);
		using var conductor = As(school, school.Conductor);
		using var office = As(school, school.Office);
		var query = $"?academicYearId={school.Year}";
		var today = (await Read<TransportAttendanceDayDto>(await office.GetAsync(Root + query))).Today;
		var prior = today.AddDays(-2);
		await factory.InSchoolAsync(school.Tenant, async services =>
		{
			var trips = services.GetRequiredService<IRepository<TransportScheduledTrip, Guid>>();
			var trip = await trips.GetAsync(school.Trip);
			trip.UpdateSchedule(trip.Name, trip.Direction, trip.OperatingDays, trip.StartTime, trip.EndTime, trip.SeatCapacity,
				trip.VehicleId, school.Conductor.StaffId, school.Driver.StaffId, false);
			await trips.UpdateAsync(trip, true);
			var legacy = new TransportAttendanceRun(Guid.NewGuid(), school.Tenant, school.Year, trip, prior,
				"Campus", "Bus", [], [], school.Driver.UserId, DateTimeOffset.UtcNow.AddDays(-2));
			await services.GetRequiredService<IRepository<TransportAttendanceRun, Guid>>().InsertAsync(legacy, true);
		});

		(await DayTrips(driver, Root + query)).ShouldBeEmpty();
		(await DayTrips(conductor, Root + query)).ShouldBeEmpty();
		await Denied(await conductor.GetAsync($"{Root}/{school.Trip}{query}"));
		var historic = $"{query}&date={prior:yyyy-MM-dd}";
		(await DayTrips(office, Root + historic)).ShouldBe([school.Trip]);
		(await DayTrips(driver, Root + historic)).ShouldBeEmpty();
		await Denied(await driver.GetAsync($"{Root}/{school.Trip}{historic}"));
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Attendance_aggregates_and_reports_require_office_roster_access()
	{
		var school = await factory.CreateSchoolAsync();
		await factory.InSchoolAsync(school.Tenant, async services =>
			await services.GetRequiredService<IRepository<UserScopeAssignment, Guid>>().InsertAsync(
				new UserScopeAssignment(Guid.NewGuid(), school.Tenant, userId: school.Driver.UserId, academicYearId: school.Year), true));
		foreach (var actor in new[] { school.Driver, school.Office })
		{
			await SetRoleGrant(school, actor, ShikshaMitra.Constants.Permissions.ShikshaMitraSubModulePermissions.TransportDashboard, true);
			await SetRoleGrant(school, actor, ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Transport.Reports.View, true);
		}
		using var driver = As(school, school.Driver);
		using var office = As(school, school.Office);
		var scope = $"?academicYearId={school.Year}";
		var dashboard = "/api/transport/dashboard/overview" + scope;
		var restricted = await Read<TransportDashboardOverviewDto>(await driver.GetAsync(dashboard));
		restricted.AttendanceAvailable.ShouldBeFalse();
		restricted.Attendance.Daily.ShouldBeEmpty();
		restricted.Attendance.Weekly.ShouldBeEmpty();
		restricted.Attendance.Monthly.ShouldBeEmpty();
		var full = await Read<TransportDashboardOverviewDto>(await office.GetAsync(dashboard));
		full.AttendanceAvailable.ShouldBeTrue();

		const string reports = "/api/transport/report-workspace";
		var crewOptions = await Read<TransportReportOptionsDto>(await driver.GetAsync(reports + "/options" + scope));
		crewOptions.ReportTypes.ShouldNotContain(report => report.Id == "DailyAttendance");
		var officeOptions = await Read<TransportReportOptionsDto>(await office.GetAsync(reports + "/options" + scope));
		officeOptions.ReportTypes.ShouldContain(report => report.Id == "DailyAttendance");
		var input = new TransportReportRequestDto { AcademicYearId = school.Year, ReportType = "DailyAttendance", From = full.ServiceDate, To = full.ServiceDate };
		await Denied(await driver.PostAsJsonAsync(reports + "/preview", input));
		await Read<TransportReportPreviewDto>(await office.PostAsJsonAsync(reports + "/preview", input));
	}

	private HttpClient As(School school, Actor actor)
	{
		var client = CreateClientAs(actor.UserId);
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestTenantIdHeader, school.Tenant.ToString());
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestRolesHeader, actor.Role);
		return client;
	}

	private Task SetRoleGrant(School school, Actor actor, string permission, bool granted) =>
		factory.InSchoolAsync(school.Tenant, services => services.GetRequiredService<IPermissionManager>()
			.SetAsync(permission, "R", actor.Role, granted));

	private static async Task<Guid[]> DayTrips(HttpClient client, string path) =>
		(await Read<TransportAttendanceDayDto>(await client.GetAsync(path))).Trips.Select(trip => trip.ScheduledTripId).ToArray();

	private static async Task<T> Read<T>(HttpResponseMessage response)
	{
		using (response)
		{
			response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
			return (await response.Content.ReadFromJsonAsync<Result<T>>(JsonOptions))!.Data!;
		}
	}

	private static async Task Denied(HttpResponseMessage response)
	{
		using (response)
			new[] { HttpStatusCode.Forbidden, HttpStatusCode.NotFound }.ShouldContain(response.StatusCode,
				await response.Content.ReadAsStringAsync());
	}
}
