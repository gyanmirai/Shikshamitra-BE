using System.Threading.Tasks;
using ShikshaMitra.Security.UserScope;
using Volo.Abp;
using Volo.Abp.Authorization;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.Finance;

public interface IFinanceAcademicScopeAccessService : IUserScopeAccessService
{
}

[RemoteService(false)]
[ExposeServices(typeof(IFinanceAcademicScopeAccessService))]
public class FinanceAcademicScopeAccessService(IUserScopeService userScopeService)
	: UserScopeAccessService(userScopeService), IFinanceAcademicScopeAccessService
{
	public override Task<UserScopeContext> GetCurrentUserScopeAsync()
	{
		if (!CurrentUser.Id.HasValue || !CurrentTenant.Id.HasValue)
			throw new AbpAuthorizationException("Finance academic scope requires a school workspace and identity.");
		return UserScopes.GetAssignedAcademicScopeAsync(CurrentUser.Id.Value);
	}
}
