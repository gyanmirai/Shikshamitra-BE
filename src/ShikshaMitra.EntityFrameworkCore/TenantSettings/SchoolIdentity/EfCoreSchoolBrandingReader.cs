using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ShikshaMitra.TenantSettings.SchoolIdentity;
using Volo.Abp;
using Volo.Abp.Authorization;
using Volo.Abp.BlobStoring;
using Volo.Abp.BlobStoring.Database.EntityFrameworkCore;
using Volo.Abp.DependencyInjection;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.EntityFrameworkCore.TenantSettings.SchoolIdentity;

public class EfCoreSchoolBrandingReader(IDbContextProvider<SchoolBrandingDbContext> contexts,
	IDbContextProvider<IBlobStoringDbContext> storage, ICurrentTenant tenant)
	: ISchoolBrandingReader, ITransientDependency
{
	public async Task<byte[]> ReadLogoContentAsync(SchoolIdentityAsset logo, CancellationToken cancellationToken)
	{
		var school = tenant.Id ?? throw new BusinessException(SchoolIdentityErrorCodes.InvalidContext);
		if (logo.TenantId != school || logo.Kind != SchoolIdentityAssetKind.Logo) throw new AbpAuthorizationException();

		// Use the configured blob connection. Resolve the default container and its content in one read.
		var db = await storage.GetDbContextAsync();
		return (await LogoContent(db, school, logo.BlobName).ToListAsync(cancellationToken)).SingleOrDefault()
			?? throw new BusinessException(SchoolIdentityErrorCodes.AssetMissing);
	}

	public async Task<SchoolBrandingAssets> ReadAsync(CancellationToken cancellationToken, bool logoOnly = false)
	{
		var school = tenant.Id ?? throw new BusinessException(SchoolIdentityErrorCodes.InvalidContext);
		var db = await contexts.GetDbContextAsync();
		var key = SchoolIdentityProfile.Key(null, null);
		if (logoOnly && db.Database.IsNpgsql())
		{
			var match = (await SelectedLogo(db, school, key).ToListAsync(cancellationToken)).SingleOrDefault();
			if (match == null) return new(null, null);
			if (match.Asset == null) throw new BusinessException(SchoolIdentityErrorCodes.AssetMissing);
			if (match.Asset.Kind != SchoolIdentityAssetKind.Logo) throw new AbpAuthorizationException();
			return new(match.Asset, null);
		}
		var profile = await db.Set<SchoolIdentityProfile>().AsNoTracking()
			.SingleOrDefaultAsync(x => x.TenantId == school && x.ScopeKey == key && !x.IsDeleted, cancellationToken);
		var choices = profile?.Choices;
		var logo = SelectedId(SchoolIdentityAssetKind.Logo);
		var banner = logoOnly ? null : SelectedId(SchoolIdentityAssetKind.Banner);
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

	// Share the exact bounded async query shapes. Compiling an enumerator never advances it.
	public static async ValueTask PrepareNavigationAsync(SchoolBrandingDbContext db, BlobStoringDbContext storage,
		CancellationToken token)
	{
		token.ThrowIfCancellationRequested();
		if (!db.Database.IsNpgsql() || !storage.Database.IsNpgsql()) return;
		await SchoolReadPlans.CompileAsync(SelectedLogo(db, Guid.Empty, SchoolIdentityProfile.Key(null, null)), token);
		await SchoolReadPlans.CompileAsync(LogoContent(storage, Guid.Empty, "school-identity/prepare"), token);
	}

	private static IQueryable<byte[]> LogoContent(IBlobStoringDbContext db, Guid school, string blobName)
	{
		var name = BlobContainerNameAttribute.GetContainerName<DefaultContainer>();
		var navigation = blobName + ISchoolBrandingReader.NavigationVariant;
		// Existing and small logos have only the original. Fetch one representation from the same snapshot.
		var content = from blob in db.Blobs
					join container in db.BlobContainers on blob.ContainerId equals container.Id
					where container.TenantId == school && container.Name == name && blob.TenantId == school &&
						(blob.Name == navigation || blob.Name == blobName)
					orderby blob.Name == navigation descending
					select blob.Content;
		return content.Take(1);
	}

	private static IQueryable<LogoMatch> SelectedLogo(SchoolBrandingDbContext db, Guid school, string key)
	{
		// The school default has no parent. Read its custom selection and owned asset in one statement.
		// Keep the left join so a broken reference cannot masquerade as an unconfigured logo.
		var selected = db.Database.SqlQuery<LogoSelection>($"""
			SELECT (p."ChoicesJson"::jsonb -> 'Logo' ->> 'AssetId')::uuid AS "AssetId"
			FROM "AppSchoolIdentityProfiles" AS p
			WHERE p."TenantId" = {school} AND p."ScopeKey" = {key} AND NOT p."IsDeleted"
				AND (p."ChoicesJson"::jsonb -> 'Logo' ->> 'Mode')::integer = {(int)SchoolIdentityAssetMode.Custom}
			""");
		var matches = from selection in selected
					  join image in db.Set<SchoolIdentityAsset>().AsNoTracking().Where(x => x.TenantId == school)
						  on selection.AssetId equals image.Id into images
					  from asset in images.DefaultIfEmpty()
					  select new LogoMatch(asset);
		return matches.Take(2);
	}

	private sealed record LogoMatch(SchoolIdentityAsset? Asset);
	private sealed record LogoSelection(Guid? AssetId);
}
