using System.Linq;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.MapperProfile;
using Xunit;

namespace ShikshaMitra.TenantSettings;

public class AcademicSetupPermissionControllerDiscovery_Tests
{
	[Fact, Trait("Module", "TenantSettings"), Trait("Tier", "Critical")]
	public void Legacy_academic_permission_service_has_no_http_actions()
	{
		using var factory = new DiscoveryFactory();
		var actions = factory.Services.GetRequiredService<IActionDescriptorCollectionProvider>()
			.ActionDescriptors.Items.OfType<ControllerActionDescriptor>().ToList();

		Assert.Contains(actions, action => action.ControllerName == "EducationBoardHierarchy");
		Assert.DoesNotContain(actions,
			action => action.ControllerTypeInfo.AsType() == typeof(AcademicSetupPermissionAppService));
	}

	private sealed class DiscoveryFactory : ShikshaMitraApiTestFactory
	{
		protected override bool InitializeTestData => false;
	}
}
