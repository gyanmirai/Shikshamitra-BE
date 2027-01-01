using ShikshaMitra.Localization;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.Localization;
using Volo.Abp.MultiTenancy;
using Volo.Abp.TenantManagement;

namespace ShikshaMitra.HostTenants;

public class HostTenantPermissionDefinitionProvider : PermissionDefinitionProvider
{
	public override void Define(IPermissionDefinitionContext context)
	{
		var support = context.AddGroup("ShikshaMitra.SupportAccess", new FixedLocalizableString("Support access"));
		support.AddPermission(HostTenantConsts.SupportDiagnostics,
			new FixedLocalizableString("Read approved school setup diagnostics"), MultiTenancySides.Host);
		support.AddPermission(HostTenantConsts.ManageSupport,
			new FixedLocalizableString("Approve and revoke setup diagnostics"), MultiTenancySides.Tenant);
		context.GetPermissionOrNull(TenantManagementPermissions.Tenants.Default)?.AddChild(
			HostTenantConsts.ManageStatusPermission,
			LocalizableString.Create<ShikshaMitraResource>("Permission:Tenants.ManageStatus"),
			multiTenancySide: MultiTenancySides.Host);
	}
}
