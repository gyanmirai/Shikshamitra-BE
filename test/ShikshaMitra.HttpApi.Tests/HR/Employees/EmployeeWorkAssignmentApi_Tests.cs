using System.Threading.Tasks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Infrastructure.Traits;
using ShikshaMitra.TenantSettings;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.HR.Employees;

// Invitation contract tests share this fixture because the base SQLite fixture uses one connection
// across DbContexts and cannot run the invitation's nested requiresNew unit of work.
// PostgreSQL tests cover transactional behavior.
public class EmployeeApplicationInvitationApiTestFactory : ShikshaMitraApiTestFactory
{
	protected override void ConfigureWebHost(IWebHostBuilder builder)
	{
		base.ConfigureWebHost(builder);
		builder.ConfigureTestServices(services => services.AddAlwaysDisableUnitOfWorkTransaction());
	}
}

public class EmployeeWorkAssignmentApi_Tests(EmployeeApplicationInvitationApiTestFactory factory)
	: IClassFixture<EmployeeApplicationInvitationApiTestFactory>
{
	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Invite_preserves_multiple_organization_ids_and_server_labels_through_public_http_read()
	{
		await new AcademicOrganizationOptionsApi_Tests(factory).AssertWorkAssignmentRoundTripAsync();
	}
}
