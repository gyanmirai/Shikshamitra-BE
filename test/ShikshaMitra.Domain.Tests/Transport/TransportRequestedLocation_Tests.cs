using System;
using Shouldly;
using Volo.Abp;
using Xunit;

namespace ShikshaMitra.Transport;

public class TransportRequestedLocation_Tests
{
	[Fact]
	public void Locations_can_be_saved_independently_without_google_coordinates()
	{
		var application = new TransportApplication(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
			TransportApplicationType.NewEnrollment, TransportMemberType.Student, null, Guid.NewGuid(), null,
			null, "Both", null, null, null, null, "Student", null, null, null, null, null, null);
		var pickup = new TransportRequestedLocation("  Pickup address ", null, null, "place-id", 23, 72);
		var drop = new TransportRequestedLocation("Drop address", null, null, null, 24, 73);
		application.RecordFamilyRequest("ParentApp", Guid.NewGuid(), pickup, drop);
		application.GetRequestedPickupLocation()!.Address.ShouldBe("Pickup address");
		application.GetRequestedPickupLocation()!.Latitude.ShouldBeNull();
		application.GetRequestedDropLocation()!.Latitude.ShouldBe(24);
		application.GetRequestSource().ShouldBe("ParentApp");
	}

	[Fact]
	public void Unpaired_coordinates_are_rejected()
	{
		Should.Throw<BusinessException>(() => new TransportRequestedLocation(null, null, null, null, 23, null).Normalize());
	}
}
