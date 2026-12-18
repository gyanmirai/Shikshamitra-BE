using System;
using System.Collections.Generic;
using System.Linq;
using ShikshaMitra.HR.Employees;
using Shouldly;
using Xunit;

namespace ShikshaMitra.Transport;

public class TransportDashboardAnalytics_Tests
{
	[Fact]
	public void Driver_name_comes_from_the_staff_profile_saved_against_the_directional_timing()
	{
		var mediumId = Guid.NewGuid();
		var tenantId = Guid.NewGuid();
		var employee = new Employee(Guid.NewGuid(), tenantId, null, "DRV-01",
			new EmployeeBasicInfo(ProfilePictureBlobName: null, LastName: "Patel", FirstName: "Asha", MiddleName: null,
				ShortName: null, EmployeeStatusType: null, DateOfBirth: null, FamilyCast: null, CastType: null, GenderType: null,
				Religion: null, MaritalStatus: null, BloodGroup: null, MobileNo: null, SecondaryMobileNo: null,
				Email: null, PanNo: "TESTPAN001", AdharNo: "111111111111", Address1: null, Address2: null,
				Address3: null, Department: null, Designation: null, DateOfJoining: null, EmployeeGroup: null, Qualification: null,
				RoleId: Guid.NewGuid(), IdentificationMark1: null, City: null, State: null, Country: null, PinCode: null, ShiftId: null),
			null, null);
		var driver = new TransportStaff(Guid.NewGuid(), tenantId, mediumId, employee.Id, TransportStaffRole.Driver,
			null, null, null, null);
		var staffById = new Dictionary<Guid, TransportStaff> { [driver.Id] = driver };
		var employeesById = new Dictionary<Guid, Employee> { [employee.Id] = employee };
		var trip = new TransportScheduledTrip(Guid.NewGuid(), tenantId, mediumId, Guid.NewGuid(), "Pickup", "Pickup", [1],
			new(7, 0), new(8, 0), 10, null, driver.Id, null, false);
		TransportDashboardAnalytics.ResolveDriverName(trip.DriverStaffId, staffById, employeesById).ShouldBe("Asha Patel");
		TransportDashboardAnalytics.ResolveDriverName(null, staffById, employeesById).ShouldBeNull();
		TransportDashboardAnalytics.ResolveDriverName(employee.Id, staffById, employeesById).ShouldBeNull();
	}

	[Fact]
	public void Attendance_buckets_count_starts_including_completed_runs()
	{
		var today = new DateOnly(2026, 12, 17);
		var result = TransportDashboardAnalytics.BuildAttendance(today, new(2026, 4, 1), new(2027, 3, 31),
			[new(today, 3, 2), new(today.AddDays(-1), 2, 2), new(today.AddDays(-8), 3, 1)]);

		result.Daily.Length.ShouldBe(7);
		result.Weekly.Length.ShouldBe(4);
		result.Monthly.Length.ShouldBe(9);
		result.Daily.Last().Started.ShouldBe(3);
		result.Daily.Last().Completed.ShouldBe(2);
		result.Weekly.Last().Started.ShouldBe(5);
		result.Weekly.Last().Completed.ShouldBe(4);
		result.Monthly.Single(row => row.Label == "Dec 2026").Started.ShouldBe(8);
		result.Monthly.ShouldNotContain(row => row.Label == "Jan 2027");
		var futureYear = TransportDashboardAnalytics.BuildAttendance(today, new(2027, 4, 1), new(2028, 3, 31), []);
		futureYear.Daily.ShouldBeEmpty();
		futureYear.Weekly.ShouldBeEmpty();
		futureYear.Monthly.ShouldBeEmpty();
	}

	[Fact]
	public void Stops_count_distinct_students_and_zones_count_the_selected_direction()
	{
		var mediumId = Guid.NewGuid();
		var tenantId = Guid.NewGuid();
		var zone = new TransportZoneArea(Guid.NewGuid(), tenantId, mediumId, "South", null);
		var first = new TransportStop(Guid.NewGuid(), tenantId, mediumId, "Stop A", "A", zone.Id.ToString(), null, 1,
			null, null, null, null);
		var next = new TransportStop(Guid.NewGuid(), tenantId, mediumId, "Stop B", "B", "North", null, 2,
			null, null, null, null);
		var sameZone = new TransportStop(Guid.NewGuid(), tenantId, mediumId, "Stop C", "C", zone.Id.ToString(), null, 2,
			null, null, null, null);
		var routeId = Guid.NewGuid();
		var student = Guid.NewGuid();
		var otherStudent = Guid.NewGuid();
		var result = TransportDashboardAnalytics.BuildDemand(
			[new(student, routeId, student, first.Id, sameZone.Id), new(otherStudent, routeId, otherStudent, first.Id, next.Id),
				new(Guid.NewGuid(), routeId, null, first.Id, first.Id)], [first, next, sameZone], [zone],
			new Dictionary<Guid, HashSet<string>> { [routeId] = ["Pickup", "Drop"] });

		result.Stops.First().StudentCount.ShouldBe(2);
		result.Stops.Last().StudentCount.ShouldBe(1);
		result.Zones.Pickup.Single().StudentCount.ShouldBe(2);
		result.Zones.Pickup.Single().ZoneName.ShouldBe("South");
		result.Zones.Drop.Sum(row => row.StudentCount).ShouldBe(2);
		result.Zones.Both.Single(row => row.ZoneName == "South").StudentCount.ShouldBe(2);
		result.Zones.Both.Single(row => row.ZoneName == "North").StudentCount.ShouldBe(1);
	}

	[Fact]
	public void Capacity_marks_unconfigured_directions_as_unknown_instead_of_zero_percent()
	{
		var mediumId = Guid.NewGuid();
		var route = new TransportRoute(Guid.NewGuid(), null, mediumId, "Route A", "A", "Both", 1, null, null,
			"Start", "End", null, null, null, null);
		var trip = new TransportScheduledTrip(Guid.NewGuid(), null, mediumId, route.Id, "Pickup", "Pickup", [1],
			new(7, 0), new(8, 0), 10, null, null, null, false);
		var stopId = Guid.NewGuid();
		var capacity = TransportDashboardAnalytics.BuildCapacity([route], [trip],
			[new(Guid.NewGuid(), route.Id, Guid.NewGuid(), stopId, stopId)]).Single();
		capacity.OccupiedSeats.ShouldBe(1);
		capacity.Capacity.ShouldBe(10);
		capacity.PickupUsagePercent.ShouldBe(10);
		capacity.DropUsagePercent.ShouldBeNull();
		capacity.PickupOccupiedSeats.ShouldBe(1);
		capacity.DropOccupiedSeats.ShouldBeNull();
		var limited = TransportDashboardAnalytics.BuildCapacity([route], [trip],
			[new(Guid.NewGuid(), route.Id, Guid.NewGuid(), stopId, stopId)], hasFullMediumScope: false).Single();
		limited.UsagePercent.ShouldBeNull();
		limited.PickupUsagePercent.ShouldBeNull();
		limited.PickupOccupiedSeats.ShouldBeNull();
		limited.DropOccupiedSeats.ShouldBeNull();
	}

	[Fact]
	public void Directional_occupancy_counts_riders_instead_of_deriving_counts_from_percentages()
	{
		var mediumId = Guid.NewGuid();
		var route = new TransportRoute(Guid.NewGuid(), null, mediumId, "Route B", "B", "Both", 1, null, null,
			"Start", "End", null, null, null, null);
		var pickup = new TransportScheduledTrip(Guid.NewGuid(), null, mediumId, route.Id, "Pickup", "Pickup", [1],
			new(7, 0), new(8, 0), 3, null, null, null, false);
		var drop = new TransportScheduledTrip(Guid.NewGuid(), null, mediumId, route.Id, "Drop", "Drop", [1],
			new(13, 0), new(14, 0), 7, null, null, null, false);
		var stopId = Guid.NewGuid();
		var student = new TransportDashboardAnalytics.Allocation(Guid.NewGuid(), route.Id, Guid.NewGuid(), stopId, stopId);
		var pickupOnly = new TransportDashboardAnalytics.Allocation(Guid.NewGuid(), route.Id, null, stopId, null);
		var capacity = TransportDashboardAnalytics.BuildCapacity([route], [pickup, drop], [student, student, pickupOnly]).Single();
		capacity.PickupOccupiedSeats.ShouldBe(2);
		capacity.DropOccupiedSeats.ShouldBe(1);
		capacity.PickupUsagePercent.ShouldBe(66.67m);
		capacity.DropUsagePercent.ShouldBe(14.29m);
		capacity.OccupiedSeats.ShouldBe(3);
	}
}
