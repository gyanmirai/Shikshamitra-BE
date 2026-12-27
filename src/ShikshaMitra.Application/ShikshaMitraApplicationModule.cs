using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.Security.Permissions;
using ShikshaMitra.Security.Roles;
using Volo.Abp.Account;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.Mapperly;
using Volo.Abp.FeatureManagement;
using Volo.Abp.Identity;
using Volo.Abp.Modularity;
using Volo.Abp.PermissionManagement;
using Volo.Abp.SettingManagement;
using Volo.Abp.TenantManagement;

namespace ShikshaMitra;

[DependsOn(
	typeof(ShikshaMitraDomainModule),
	typeof(AbpMapperlyModule),
	typeof(AbpAccountApplicationModule),
	typeof(ShikshaMitraApplicationContractsModule),
	typeof(AbpIdentityApplicationModule),
	typeof(AbpPermissionManagementApplicationModule),
	typeof(AbpTenantManagementApplicationModule),
	typeof(AbpFeatureManagementApplicationModule),
	typeof(AbpSettingManagementApplicationModule)
	)]
public class ShikshaMitraApplicationModule : AbpModule
{
	public override void ConfigureServices(ServiceConfigurationContext context)
	{
		context.Services.AddHttpContextAccessor();
		context.Services.AddNotificationSources();
		Configure<AbpPermissionOptions>(options =>
		{
			options.ValueProviders.Remove<RolePermissionValueProvider>();
			options.ValueProviders.Add<DatabaseRolePermissionValueProvider>();
			options.ValueProviders.Add<UserPermissionDenyValueProvider>();
		});
		SharedDataProtection.Configure(context.Services, context.Services.GetConfiguration());
		context.Services.Replace(ServiceDescriptor.Transient<IPermissionAppService, ShikshaMitraPermissionAppService>());
		context.Services.Replace(ServiceDescriptor.Transient<PermissionAppService, ShikshaMitraPermissionAppService>());
		context.Services.Replace(ServiceDescriptor.Transient<IIdentityRoleAppService, SchoolIdentityRoleAppService>());
		context.Services.Replace(ServiceDescriptor.Transient<IdentityRoleAppService, SchoolIdentityRoleAppService>());

		context.Services.AddMapperlyObjectMapper();
	}
}
