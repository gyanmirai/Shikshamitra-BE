using System;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Security.UserScope;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Users;

namespace ShikshaMitra.HR.Employees.Onboarding;

internal static class OnboardingOperatorFixture
{
	internal static async Task GrantSchoolScopeAsync(IServiceProvider services)
	{
		var school = services.GetRequiredService<ICurrentTenant>().Id!.Value;
		var actor = services.GetRequiredService<ICurrentUser>().Id!.Value;
		var users = services.GetRequiredService<IIdentityUserRepository>();
		if (await users.FindAsync(actor) == null)
			await users.InsertAsync(new IdentityUser(actor, $"operator-{actor:N}", $"operator-{actor:N}@example.test", school));
		await services.GetRequiredService<IRepository<UserScopeAssignment, Guid>>().InsertAsync(
			new UserScopeAssignment(Guid.NewGuid(), school, userId: actor));
	}
}
