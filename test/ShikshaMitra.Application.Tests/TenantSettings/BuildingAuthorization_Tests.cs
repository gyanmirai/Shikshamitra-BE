using System;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.TenantSettings.RoomsManagement.Buildings;
using Shouldly;
using Volo.Abp.Authorization;
using Volo.Abp.DependencyInjection;
using Xunit;

namespace ShikshaMitra.TenantSettings;

public class BuildingAuthorization_Tests
{
	[Theory]
	[InlineData("list", ShikshaMitraSubmodulePermissions.InstituteSetup.BuildingManagement.View)]
	[InlineData("get", ShikshaMitraSubmodulePermissions.InstituteSetup.BuildingManagement.View)]
	[InlineData("create", ShikshaMitraSubmodulePermissions.InstituteSetup.BuildingManagement.Add)]
	[InlineData("update", ShikshaMitraSubmodulePermissions.InstituteSetup.BuildingManagement.Add)]
	[InlineData("delete", ShikshaMitraSubmodulePermissions.InstituteSetup.BuildingManagement.Delete)]
	public async Task Direct_calls_require_exact_building_permissions_before_accessing_storage(string operation, string policy)
	{
		var authorization = Substitute.For<IAbpAuthorizationService>();
		authorization.CurrentPrincipal.Returns(new ClaimsPrincipal(new ClaimsIdentity()));
		authorization.AuthorizeAsync(Arg.Any<ClaimsPrincipal>(), Arg.Any<object?>(), Arg.Any<string>())
			.Returns(Task.FromResult(AuthorizationResult.Failed()));
		using var services = new ServiceCollection().AddSingleton<IAuthorizationService>(authorization).BuildServiceProvider();
		var service = new BuildingAppService(null!, null!, null!)
		{
			LazyServiceProvider = new AbpLazyServiceProvider(services)
		};
		var id = Guid.NewGuid();
		Func<Task> action = operation switch
		{
			"list" => () => service.GetListAsync(),
			"get" => () => service.GetAsync(id),
			"create" => () => service.CreateAsync(new()),
			"update" => () => service.UpdateAsync(id, new()),
			"delete" => () => service.DeleteAsync(id),
			_ => throw new ArgumentOutOfRangeException(nameof(operation))
		};
		(await Should.ThrowAsync<AbpAuthorizationException>(action)).Data["PolicyName"].ShouldBe(policy);
	}
}
