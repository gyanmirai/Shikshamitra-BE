using System.Threading.Tasks;
using NSubstitute;
using Shouldly;
using Volo.Abp.Authorization.Permissions;
using Xunit;
using Permissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR;

namespace ShikshaMitra.HR.ProfessionalManagement;

public class PerformanceLegacyOutcomeAuthorization_Tests
{
	[Theory]
	[InlineData(null, false)]
	[InlineData(Permissions.ProfessionalManagement.View, false)]
	[InlineData(Permissions.PerformanceManagement.View, false)]
	[InlineData(Permissions.PerformanceManagement.ViewConfidentialOutcome, true)]
	public async Task Confidential_projection_requires_the_exact_action(string? grant, bool expected)
	{
		var permissions = Substitute.For<IPermissionChecker>();
		permissions.IsGrantedAsync(Arg.Any<string>()).Returns(call => call.Arg<string>() == grant);
		var authorization = new ProfessionalManagementAuthorizationService(permissions, null!, null!, null!, null!);
		(await authorization.CanViewConfidentialOutcomeAsync()).ShouldBe(expected);
	}
}
