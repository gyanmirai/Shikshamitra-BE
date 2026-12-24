using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using NSubstitute;
using ShikshaMitra.Security.Permissions;
using Shouldly;
using ShikshaMitra.Security.UserScope;
using Volo.Abp.Users;
using Volo.Abp.Authorization;
using Volo.Abp.Authorization.Permissions;
using Xunit;

namespace ShikshaMitra.HR.Employees.Onboarding;

public class EmployeeOnboardingAcademicScopeAssigner_Tests
{
	[Fact]
	public async Task Bulk_assign_does_not_allow_delegating_unassigned_branches()
	{
		var checker = Substitute.For<IPermissionChecker>();
		checker.IsGrantedAsync(ShikshaMitraPermissions.UserScope.BulkAssign).Returns(true);
		var authority = Substitute.For<IUserScopeService>();
		var user = Substitute.For<ICurrentUser>();
		var actorId = Guid.NewGuid();
		user.Id.Returns(actorId);
		authority.GetAssignedAcademicScopeAsync(actorId).Returns(new UserScopeContext());
		var assigner = new EmployeeOnboardingAcademicScopeAssigner(
			null!, null!, null!, null!, checker, new HrUserScopeAccessService(null!, authority, null!), user);
		await Should.ThrowAsync<AbpAuthorizationException>(() =>
			assigner.ValidateAsync(Guid.NewGuid(), [new EmployeeApplicationAcademicScopeDto()]));
	}

	[Fact]
	public async Task ValidateAsync_Should_Require_Bulk_Assign_Permission_Before_Hierarchy_Access()
	{
		var permissionChecker = Substitute.For<IPermissionChecker>();
		permissionChecker
			.IsGrantedAsync(ShikshaMitraPermissions.UserScope.BulkAssign)
			.Returns(false);
		var assigner = new EmployeeOnboardingAcademicScopeAssigner(
			null!,
			null!,
			null!,
			null!,
			permissionChecker, null!, null!);

		var exception = await Should.ThrowAsync<AbpAuthorizationException>(() =>
			assigner.ValidateAsync(
				Guid.NewGuid(),
				new List<EmployeeApplicationAcademicScopeDto>
				{
					new() { EducationBoardId = Guid.NewGuid() }
				}));

		exception.Message.ShouldContain(ShikshaMitraPermissions.UserScope.BulkAssign);
		await permissionChecker.Received(1)
			.IsGrantedAsync(ShikshaMitraPermissions.UserScope.BulkAssign);
	}
}
