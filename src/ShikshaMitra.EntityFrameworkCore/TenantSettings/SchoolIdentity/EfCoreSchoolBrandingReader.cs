using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ShikshaMitra.TenantSettings.SchoolIdentity;
using Volo.Abp;
using Volo.Abp.Authorization;
using Volo.Abp.DependencyInjection;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.EntityFrameworkCore.TenantSettings.SchoolIdentity;

public class EfCoreSchoolBrandingReader(IDbContextProvider<SchoolBrandingDbContext> contexts, ICurrentTenant tenant)
	: ISchoolBrandingReader, ITransientDependency
{
	public async Task<SchoolBrandingAssets> ReadAsync(CancellationToken cancellationToken)
	{
		var school = tenant.Id ?? throw new BusinessException(SchoolIdentityErrorCodes.InvalidContext);
		var db = await contexts.GetDbContextAsync();
		var key = SchoolIdentityProfile.Key(null, null);
		var profile = await db.Set<SchoolIdentityProfile>().AsNoTracking()
			.SingleOrDefaultAsync(x => x.TenantId == school && x.ScopeKey == key && !x.IsDeleted, cancellationToken);
		var choices = profile?.Choices;
		var logo = SelectedId(SchoolIdentityAssetKind.Logo);
		var banner = SelectedId(SchoolIdentityAssetKind.Banner);
		if (logo == null && banner == null) return new(null, null);

		var files = await db.Set<SchoolIdentityAsset>().AsNoTracking()
			.Where(x => x.TenantId == school && (x.Id == logo || x.Id == banner))
			.ToListAsync(cancellationToken);
		return new(Find(logo, SchoolIdentityAssetKind.Logo), Find(banner, SchoolIdentityAssetKind.Banner));

		Guid? SelectedId(SchoolIdentityAssetKind kind)
		{
			var selection = SchoolIdentityResolver.Resolve(kind, choices, null, null).Selection;
			if (selection.Mode != SchoolIdentityAssetMode.Custom) return null;
			return selection.AssetId ?? throw new BusinessException(SchoolIdentityErrorCodes.AssetMissing);
		}

		SchoolIdentityAsset? Find(Guid? id, SchoolIdentityAssetKind kind)
		{
			if (id == null) return null;
			var file = files.Find(x => x.Id == id) ?? throw new BusinessException(SchoolIdentityErrorCodes.AssetMissing);
			if (file.Kind != kind) throw new AbpAuthorizationException();
			return file;
		}
	}
}
