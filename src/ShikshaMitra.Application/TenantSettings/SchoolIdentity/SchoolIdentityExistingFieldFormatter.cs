using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.TenantSettings.AcademicSetups.Formatting;
using ShikshaMitra.TenantSettings.Formatting;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Guids;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.TenantSettings.SchoolIdentity;

public class SchoolIdentityExistingFieldFormatter(
	IRepository<SchoolIdentityProfile, Guid> profiles,
	IRepository<SchoolIdentityRevision, Guid> revisions,
	SchoolIdentityScopeAccess access,
	IAuthorizationService authorization,
	ICurrentTenant currentTenant,
	IGuidGenerator guids) : ITransientDependency
{
	public async Task ApplyAsync(IReadOnlyDictionary<string, AcademicTextCase> rules)
	{
		await access.EnsureAsync(null, null, manage: true);
		var tenantId = currentTenant.GetId();
		foreach (var profile in await profiles.GetListAsync(x => x.TenantId == tenantId))
		{
			var choices = profile.Choices;
			var signature = choices.Signature;
			if (signature.Mode != SchoolIdentityAssetMode.Custom) continue;

			var formatted = signature with
			{
				PrincipalName = rules["principalName"] == AcademicTextCase.Default ? signature.PrincipalName
					: InstituteFieldFormattingCatalog.Required(rules, "principalName", signature.PrincipalName!, 128),
				Designation = rules["designation"] == AcademicTextCase.Default ? signature.Designation
					: InstituteFieldFormattingCatalog.Required(rules, "designation", signature.Designation!, 128)
			};
			if (formatted == signature) continue;

			if (profile.EducationBoardId.HasValue)
				await authorization.CheckAsync(SchoolIdentityPermissions.ManageOverrides);
			profile.Replace(choices with { Signature = formatted }, profile.ConcurrencyStamp);
			await revisions.InsertAsync(new(guids.Create(), profile, "Applied field formatting to the signature"));
		}
	}
}
