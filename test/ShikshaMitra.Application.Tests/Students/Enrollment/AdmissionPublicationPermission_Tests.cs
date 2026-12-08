using System;
using System.Linq;
using System.Threading.Tasks;
using NSubstitute;
using ShikshaMitra.Constants.Permissions;
using Shouldly;
using Volo.Abp.Authorization.Permissions;
using Xunit;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public class AdmissionPublicationPermission_Tests
{
	[Theory]
	[InlineData(ShikshaMitraSubmodulePermissions.Students.AdmissionOfferings.View)]
	[InlineData(ShikshaMitraSubmodulePermissions.Students.AdmissionOfferings.Edit)]
	[InlineData(ShikshaMitraSubmodulePermissions.Students.AdmissionApplications.View)]
	[InlineData(ShikshaMitraSubmodulePermissions.Students.AdmissionInquiries.View)]
	public async Task Missing_grant_hides_all_linked_offering_population(string denied)
	{
		var checker = Substitute.For<IPermissionChecker>();
		checker.IsGrantedAsync(Arg.Any<string>()).Returns(call => call.Arg<string>() != denied);
		var service = new AdmissionPublicationPopulationReader(null!, null!, null!, null!, checker);
		var offering = new AdmissionOffering(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), null, Guid.NewGuid(), Guid.NewGuid(),
			Guid.NewGuid(), Guid.NewGuid(), "CLASS-2", true, null, null);
		(await service.GetVisiblePopulationAsync(new[] { offering }.AsQueryable())).ShouldBeNull();
	}
}
