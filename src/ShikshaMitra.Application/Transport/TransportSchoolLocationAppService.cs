using System;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Settings;
using ShikshaMitra.TenantSettings.InitialSetup;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.SettingManagement;
using Volo.Abp.TenantManagement;

namespace ShikshaMitra.Transport;

[Authorize(ShikshaMitraSubmodulePermissions.Transport.Settings_SchoolLocation.View)]
[RemoteService(false)]
public class TransportSchoolLocationAppService(ITenantRepository tenants, ISettingManager settings)
	: ApplicationService, ITransportSchoolLocationAppService
{
	private const string SettingName = ShikshaMitraSettingDefinitionProvider.TransportSchoolLocation;

	public virtual async Task<TransportSchoolLocationDto> GetAsync()
	{
		var tenantId = RequireTenantId();
		var tenant = await tenants.GetAsync(tenantId);
		var address = new TransportSchoolAddressDto(
			ReadText(tenant, "InstituteName", tenant.Name),
			ReadText(tenant, "Address1"), ReadText(tenant, "Address2"), ReadText(tenant, "Address3"),
			ReadText(tenant, "City"), ReadText(tenant, "State"), ReadText(tenant, "PostalCode"),
			ReadText(tenant, "Country"));
		var location = await ReadSavedPinAsync(settings, tenantId);
		return new TransportSchoolLocationDto(address, location);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Transport.Settings_SchoolLocation.Add)]
	public virtual async Task<TransportSchoolPinDto> SaveAsync(TransportSchoolPinDto input)
	{
		var tenantId = RequireTenantId();
		var saved = input with { PlaceId = input.PlaceId.Trim() };
		await settings.SetForTenantAsync(tenantId, SettingName, JsonSerializer.Serialize(saved), forceToSet: true);
		return saved;
	}

	private Guid RequireTenantId() => CurrentTenant.Id ?? throw new AbpAuthorizationException();

	internal static async Task<TransportSchoolPinDto?> ReadSavedPinAsync(ISettingManager settings, Guid tenantId)
	{
		var stored = await settings.GetOrNullForTenantAsync(SettingName, tenantId, fallback: false);
		return stored is null ? null : JsonSerializer.Deserialize<TransportSchoolPinDto>(stored);
	}

	private static string ReadText(Tenant tenant, string name, string fallback = "") =>
		InitialSetupStatusReader.ReadTenantText(tenant, name).Trim() is { Length: > 0 } value
			? value
			: fallback;
}
