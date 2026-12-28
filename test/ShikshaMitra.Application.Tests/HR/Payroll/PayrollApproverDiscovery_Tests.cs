using System;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.Security.Permissions;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.PermissionManagement;
using Volo.Abp.Security.Claims;
using Xunit;
using Payslips = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR.PayrollManagement_GenerateSalarySlip;
using Permission = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR.PayrollManagement_RunPayroll;

namespace ShikshaMitra.HR.Payroll;

public class PayrollApproverDiscovery_Tests
	: ShikshaMitraApplicationTestBase<ShikshaMitraApplicationTestModule>
{
	[Fact]
	public async Task Picker_matches_live_grants_within_the_first_hundred_active_candidates()
	{
		var tenantId = Guid.NewGuid();
		using var tenant = GetRequiredService<ICurrentTenant>().Change(tenantId);
		var admin = new IdentityRole(Guid.NewGuid(), "admin", tenantId);
		var approver = new IdentityRole(Guid.NewGuid(), "Payroll Approver", tenantId);
		var manager = User("manager", admin);
		var inherited = User("approver-01", approver);
		var direct = User("approver-02");
		var denied = User("approver-03", approver);
		var activeAdmin = User("approver-04", admin);
		var inactiveAdmin = User("approver-00", admin);
		inactiveAdmin.SetIsActive(false);
		var partial = User("approver-05");
		var withoutPayslips = User("approver-06");
		var overflow = User("approver-999", admin);

		await WithUnitOfWorkAsync(async () =>
		{
			var roles = GetRequiredService<IRepository<IdentityRole, Guid>>();
			var users = GetRequiredService<IRepository<IdentityUser, Guid>>();
			await roles.InsertManyAsync([admin, approver], autoSave: true);
			var padding = Enumerable.Range(10, 95).Select(number => User($"approver-{number:D3}"));
			await users.InsertManyAsync(new[] { manager, inherited, direct, denied, activeAdmin, inactiveAdmin, partial, withoutPayslips, overflow }
				.Concat(padding), autoSave: true);
			var grants = GetRequiredService<IPermissionManager>();
			await grants.SetAsync(Permission.View, "R", approver.Name, true);
			await grants.SetAsync(Permission.Lock, "R", approver.Name, true);
			await grants.SetAsync(Payslips.View, "R", approver.Name, true);
			await grants.SetAsync(Permission.View, "U", direct.Id.ToString(), true);
			await grants.SetAsync(Permission.Lock, "U", direct.Id.ToString(), true);
			await grants.SetAsync(Payslips.View, "U", direct.Id.ToString(), true);
			await grants.SetAsync(Permission.View, "U", partial.Id.ToString(), true);
			await grants.SetAsync(Permission.View, "U", withoutPayslips.Id.ToString(), true);
			await grants.SetAsync(Permission.Lock, "U", withoutPayslips.Id.ToString(), true);
			var denies = GetRequiredService<IUserPermissionDenyStore>();
			await denies.SetDeniedAsync(denied.Id, Permission.Lock, true);
			await denies.SetDeniedAsync(activeAdmin.Id, Permission.Lock, true);
		});

		using var principal = GetRequiredService<ICurrentPrincipalAccessor>().Change(new ClaimsPrincipal(
			new ClaimsIdentity([new Claim(AbpClaimTypes.UserId, manager.Id.ToString()),
				new Claim(AbpClaimTypes.TenantId, tenantId.ToString())], "test")));
		var checker = ActivatorUtilities.CreateInstance<ShikshaMitraPermissionChecker>(ServiceProvider);
		var access = ActivatorUtilities.CreateInstance<PayrollApprovalAccess>(ServiceProvider, checker);
		await WithUnitOfWorkAsync(async () =>
		{
			var matches = await access.GetApproversAsync(" APPROVER- ");
			matches.Select(user => user.Id).ShouldBe(new[] { inherited.Id, direct.Id, activeAdmin.Id });
			foreach (var match in matches)
				(await access.CanApproveAsync(match.Id, selfFinalize: false)).ShouldBeTrue();
			foreach (var rejected in new[] { inactiveAdmin, denied, partial })
				(await access.CanApproveAsync(rejected.Id, selfFinalize: false)).ShouldBeFalse();
			// Corrections cannot be opened without payslip access, so this person is not offered as the approver.
			(await access.CanBeDesignatedApproverAsync(withoutPayslips.Id)).ShouldBeFalse();
			(await access.CanApproveAsync(overflow.Id, selfFinalize: false)).ShouldBeTrue();

			var users = GetRequiredService<IIdentityUserRepository>();
			var formerAdmin = await users.GetAsync(activeAdmin.Id, includeDetails: true);
			formerAdmin.RemoveRole(admin.Id);
			await users.UpdateAsync(formerAdmin, autoSave: true);
			(await access.CanApproveAsync(formerAdmin.Id, selfFinalize: false)).ShouldBeFalse();
		});

		IdentityUser User(string userName, IdentityRole? role = null)
		{
			var user = new IdentityUser(Guid.NewGuid(), userName, $"{userName}@example.test", tenantId);
			if (role != null) user.AddRole(role.Id);
			return user;
		}
	}
}
