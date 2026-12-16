using System.Threading.Tasks;
using ShikshaMitra.HR.Audit;
using ShikshaMitra.Security.UserScope;
using Shouldly;
using Volo.Abp.Authorization;
using Xunit;

namespace ShikshaMitra.HR.Policies;

public partial class HrPolicyAppService_Tests
{
	[Fact]
	public async Task Hr_Audit_Trail_Should_Deny_An_Existing_Actor_Without_School_Or_Stage_Scope()
	{
		var userId = await WithUnitOfWorkAsync(() => HrSchoolScopeTestHelper.EnsureCurrentIdentityAsync(ServiceProvider));
		var context = await CreatePolicyContextAsync();
		var scope = await WithUnitOfWorkAsync(() => GetRequiredService<IUserScopeService>().GetUserScopeAsync(userId));
		scope.TenantId.ShouldBe(_currentTenant.Id);
		HrUserScopeAccess.HasAnyConcreteHrStageAccess(scope).ShouldBeFalse();

		await Should.ThrowAsync<AbpAuthorizationException>(() =>
			_auditTrail.GetListAsync(new HrAuditEventListRequestDto { MaxResultCount = 20 }));
		await Should.ThrowAsync<AbpAuthorizationException>(() =>
			_auditTrail.GetEntityEventsAsync("payroll_policy", context.PayrollPolicy.Id,
				new HrAuditEventListRequestDto { MaxResultCount = 20 }));
	}
}
