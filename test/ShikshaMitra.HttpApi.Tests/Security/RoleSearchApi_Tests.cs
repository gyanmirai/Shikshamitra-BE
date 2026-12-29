using System.Net.Http.Json;
using System.Threading.Tasks;
using ShikshaMitra.Infrastructure.Auth;
using Shouldly;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Identity;
using Xunit;

namespace ShikshaMitra.Security;

[Trait("Module", "Security"), Trait("Tier", "Critical")]
public class RoleSearchApi_Tests
{
	[Fact]
	public async Task Search_should_ignore_case_and_only_return_matching_roles_in_the_current_tenant()
	{
		await using var factory = new RoleDeletionTestFactory();
		var school = await factory.SeedAsync(roleName: "Teacher");
		await factory.SeedAsync(roleName: "Teaching Assistant");
		using var client = factory.CreateClient();
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestTenantIdHeader, school.TenantId.ToString());

		foreach (var filter in new[] { "Tea", "tea", "TEA", "aCh", "missing" })
		{
			var page = await client.GetFromJsonAsync<PagedResultDto<IdentityRoleDto>>(
				$"/api/identity/roles?filter={filter}&sorting=name%20asc,id&maxResultCount=1");
			page!.TotalCount.ShouldBe(filter == "missing" ? 0L : 1L, filter);
			if (filter == "missing")
				page.Items.ShouldBeEmpty();
			else
				page.Items.ShouldHaveSingleItem().Id.ShouldBe(school.RoleId);
		}
	}
}
