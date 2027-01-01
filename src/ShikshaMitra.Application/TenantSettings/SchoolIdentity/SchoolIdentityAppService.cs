using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.HostTenants;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Auditing;
using Volo.Abp.Authorization;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.BlobStoring;
using Volo.Abp.Data;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.TenantManagement;
using Volo.Abp.Threading;

namespace ShikshaMitra.TenantSettings.SchoolIdentity;

[Authorize]
[RemoteService(false)]
public partial class SchoolIdentityAppService(
	Lazy<IRepository<SchoolIdentityProfile, Guid>> profiles,
	Lazy<IRepository<SchoolIdentityAsset, Guid>> assets,
	Lazy<IRepository<SchoolIdentityRevision, Guid>> revisions,
	Lazy<IBlobContainer> blobs,
	Lazy<IPermissionChecker> permissionChecker,
	SchoolIdentityScopeAccess access,
	Lazy<SchoolIdentityReadService> reader,
	Lazy<SchoolIdentityDocumentService> documents,
	Lazy<IRepository<IdentityUser, Guid>> identityUsers,
	ITenantLookupRepository tenants,
	ISchoolBrandingReader brandingReader) : ApplicationService, ISchoolIdentityAppService
{
	public async Task<SchoolIdentityProfileDto> GetAsync(SchoolIdentityContextDto input)
	{
		await AuthorizationService.CheckAsync(SchoolIdentityPermissions.View);
		var year = await access.EnsureAsync(input.BoardId, input.MediumId, organizationId: input.OrganizationId);
		var result = await reader.Value.ReadAsync(input.BoardId, input.MediumId, year,
			await permissionChecker.Value.IsGrantedAsync(SchoolIdentityPermissions.AccessSignature), organizationId: input.OrganizationId);
		result.CanManage = await permissionChecker.Value.IsGrantedAsync(input.BoardId.HasValue
			? SchoolIdentityPermissions.ManageOverrides : SchoolIdentityPermissions.ManageDefaults)
			&& await access.CanManageAsync(input.BoardId, input.MediumId, year, input.OrganizationId);
		return result;
	}

	public async Task<SchoolIdentityProfileDto> UpdateAsync(SchoolIdentityUpdateDto input)
	{
		await AuthorizationService.CheckAsync(SchoolIdentityPermissions.View);
		await AuthorizationService.CheckAsync(input.BoardId.HasValue ? SchoolIdentityPermissions.ManageOverrides : SchoolIdentityPermissions.ManageDefaults);
		if (input.Choices == null) throw new BusinessException(SchoolIdentityErrorCodes.InvalidSelection);
		var year = await access.EnsureAsync(input.BoardId, input.MediumId, manage: true, organizationId: input.OrganizationId);
		var profile = await reader.Value.FindAsync(input.BoardId, input.MediumId, input.OrganizationId);
		if (profile == null && input.ConcurrencyStamp != "") throw new AbpDbConcurrencyException();
		if (profile != null && profile.ConcurrencyStamp != input.ConcurrencyStamp) throw new AbpDbConcurrencyException();
		var original = profile?.Choices ?? new();
		if (input.Choices.Signature != null) await AuthorizationService.CheckAsync(SchoolIdentityPermissions.AccessSignature);
		var choices = await PrepareChoicesAsync(input.Choices, original);
		await RetainAssetsAsync(choices, original, schoolDefault: !input.BoardId.HasValue);
		if (profile == null)
		{
			profile = new(GuidGenerator.Create(), CurrentTenant.Id!.Value, year, input.BoardId, input.MediumId, input.OrganizationId);
			profile.Replace(choices, profile.ConcurrencyStamp);
			await profiles.Value.InsertAsync(profile, autoSave: true);
		}
		else
		{
			profile.Replace(choices, input.ConcurrencyStamp);
			await profiles.Value.UpdateAsync(profile, autoSave: true);
		}
		await revisions.Value.InsertAsync(new(GuidGenerator.Create(), profile, "Updated school identity"));
		return await GetAsync(new() { BoardId = input.BoardId, MediumId = input.MediumId, OrganizationId = input.OrganizationId });
	}

	private async Task RetainAssetsAsync(SchoolIdentityChoices choices, SchoolIdentityChoices original, bool retain = true,
		bool schoolDefault = false)
	{
		foreach (var kind in Enum.GetValues<SchoolIdentityAssetKind>())
		{
			var selection = choices.Get(kind);
			if (selection.Mode != SchoolIdentityAssetMode.Custom) continue;
			var asset = await assets.Value.GetAsync(selection.AssetId!.Value);
			if (asset.TenantId != CurrentTenant.Id || asset.Kind != kind) throw new BusinessException(SchoolIdentityErrorCodes.AssetInvalid);
			if (!asset.IsRetained && asset.CreatorId != CurrentUser.Id) throw new AbpAuthorizationException();
			if (original.Get(kind).AssetId != asset.Id)
				await access.EnsureAsync(asset.EducationBoardId, asset.EducationMediumId, manage: !asset.IsRetained, organizationId: asset.OrganizationId);
			if (retain)
			{
				// Prepare the immutable navigation copy once at first retention, never during a read or draft preview.
				if (schoolDefault && kind == SchoolIdentityAssetKind.Logo && !asset.IsRetained &&
					Math.Max(asset.Width, asset.Height) > SchoolNavigationLogo.Edge)
				{
					var originalBytes = await blobs.Value.GetAllBytesAsync(asset.BlobName);
					var thumbnail = SchoolNavigationLogo.Render(originalBytes, asset.ContentType);
					if (thumbnail.Length < originalBytes.Length)
						await blobs.Value.SaveAsync(asset.BlobName + SchoolNavigationLogo.Variant, thumbnail, overrideExisting: false);
				}
				asset.Retain();
				await assets.Value.UpdateAsync(asset);
			}
		}
	}

	public async Task<SchoolIdentityProfileDto> CopyAsync(SchoolIdentityCopyDto input)
	{
		await AuthorizationService.CheckAsync(SchoolIdentityPermissions.View);
		await AuthorizationService.CheckAsync(SchoolIdentityPermissions.ManageOverrides);
		await AuthorizationService.CheckAsync(SchoolIdentityPermissions.AccessSignature);
		var sourceYear = await access.EnsureAsync(input.SourceBoardId, input.SourceMediumId, manage: true, organizationId: input.SourceOrganizationId);
		var targetYear = await access.EnsureAsync(input.TargetBoardId, input.TargetMediumId, manage: true, organizationId: input.TargetOrganizationId);
		if (sourceYear == targetYear || input.SourceMediumId.HasValue != input.TargetMediumId.HasValue
			|| input.SourceOrganizationId.HasValue != input.TargetOrganizationId.HasValue)
			throw new BusinessException(SchoolIdentityErrorCodes.CopyContextInvalid);
		var source = await reader.Value.FindAsync(input.SourceBoardId, input.SourceMediumId, input.SourceOrganizationId);
		if (source == null) throw new BusinessException(SchoolIdentityErrorCodes.SourceOverrideMissing);
		var result = await UpdateAsync(new()
		{
			BoardId = input.TargetBoardId, MediumId = input.TargetMediumId, OrganizationId = input.TargetOrganizationId,
			ConcurrencyStamp = input.TargetConcurrencyStamp, Choices = SchoolIdentityMapping.Dto(source.Choices, true)
		});
		var target = await reader.Value.FindAsync(input.TargetBoardId, input.TargetMediumId, input.TargetOrganizationId);
		await revisions.Value.InsertAsync(new(GuidGenerator.Create(), target!, $"Copied from profile {source.Id}"));
		return result;
	}

	// The controller records safe request metadata. This call receives the raw file.
	[DisableAuditing]
	public async Task<SchoolIdentityAssetDto> UploadAsync(SchoolIdentityAssetKind kind, Guid? boardId, Guid? mediumId,
		string fileName, byte[] bytes, Guid? organizationId = null)
	{
		await AuthorizationService.CheckAsync(SchoolIdentityPermissions.View);
		await AuthorizationService.CheckAsync(boardId.HasValue ? SchoolIdentityPermissions.ManageOverrides : SchoolIdentityPermissions.ManageDefaults);
		if (kind == SchoolIdentityAssetKind.Signature) await AuthorizationService.CheckAsync(SchoolIdentityPermissions.AccessSignature);
		await access.EnsureAsync(boardId, mediumId, manage: true, organizationId: organizationId);
		var (type, width, height) = SchoolIdentityImageValidation.Validate(kind, bytes);
		var id = GuidGenerator.Create();
		var name = Path.GetFileName(fileName);
		if (string.IsNullOrWhiteSpace(name) || name.Length > 256) throw new BusinessException(SchoolIdentityErrorCodes.FileNameInvalid);
		var blobName = $"school-identity/{CurrentTenant.Id:N}/{id:N}";
		await blobs.Value.SaveAsync(blobName, bytes, overrideExisting: false);
		var asset = new SchoolIdentityAsset(id, CurrentTenant.Id!.Value, kind, blobName, name, type, bytes.LongLength, width, height, boardId, mediumId, organizationId);
		await assets.Value.InsertAsync(asset, autoSave: true);
		return SchoolIdentityMapping.Dto(asset);
	}

	public async Task<SchoolIdentityAssetDownloadDto> DownloadAsync(Guid id, SchoolIdentityContextDto input)
	{
		await AuthorizationService.CheckAsync(SchoolIdentityPermissions.View);
		var year = await access.EnsureAsync(input.BoardId, input.MediumId, organizationId: input.OrganizationId);
		var asset = await assets.Value.GetAsync(id);
		if (asset.TenantId != CurrentTenant.Id) throw new BusinessException(SchoolIdentityErrorCodes.AssetInvalid);
		var signature = asset.Kind == SchoolIdentityAssetKind.Signature;
		if (signature) await AuthorizationService.CheckAsync(SchoolIdentityPermissions.AccessSignature);
		var profile = await reader.Value.ReadAsync(input.BoardId, input.MediumId, year, signature, organizationId: input.OrganizationId);
		var selectedId = profile.Choices.Signature?.AssetId;
		var referenced = profile.Effective.Values.Any(x => x.Selection.AssetId == id)
			|| profile.Choices.Logo.AssetId == id || profile.Choices.Banner.AssetId == id || selectedId == id;
		var ownDraft = asset.CreatorId.HasValue && asset.CreatorId == CurrentUser.Id && !asset.IsRetained
			&& asset.EducationBoardId == input.BoardId && asset.EducationMediumId == input.MediumId && asset.OrganizationId == input.OrganizationId;
		if (!referenced && !ownDraft)
		{
			if (!asset.IsRetained) throw new AbpAuthorizationException();
			await access.EnsureAsync(asset.EducationBoardId, asset.EducationMediumId, organizationId: asset.OrganizationId);
		}
		return new() { Content = await blobs.Value.GetAllBytesAsync(asset.BlobName), ContentType = asset.ContentType, FileName = asset.FileName };
	}

	public async Task<SchoolBrandingDto> GetBrandingAsync()
	{
		var (tenant, images) = await ReadBrandingAsync();
		var branding = InstituteBranding.Read(tenant);
		branding.Logo = BrandingAsset(images.Logo);
		branding.Banner = BrandingAsset(images.Banner);
		return branding;
	}

	private async Task<(Tenant, SchoolBrandingAssets)> ReadBrandingAsync(bool logoOnly = false)
	{
		if (!CurrentUser.IsAuthenticated) throw new AbpAuthorizationException();
		await access.EnsureAsync(null, null);
		var school = CurrentTenant.Id!.Value;
		var token = LazyServiceProvider.LazyGetRequiredService<ICancellationTokenProvider>().Token;
		Tenant tenant;
		using (CurrentTenant.Change(null))
			tenant = await tenants.GetAsync(school, includeDetails: false, cancellationToken: token);
		return (tenant, await brandingReader.ReadAsync(token, logoOnly));
	}

	private static SchoolBrandingAssetDto? BrandingAsset(SchoolIdentityAsset? asset) =>
		asset == null ? null : new() { Id = asset.Id, ContentType = asset.ContentType, Width = asset.Width, Height = asset.Height };

	public async Task<SchoolBrandingImageDto?> GetBrandingAssetAsync(SchoolIdentityAssetKind kind, string? ifNoneMatch = null,
		bool navigation = false)
	{
		if (kind is not (SchoolIdentityAssetKind.Logo or SchoolIdentityAssetKind.Banner)) throw new AbpAuthorizationException();
		if (navigation && kind != SchoolIdentityAssetKind.Logo) throw new AbpAuthorizationException();
		var (_, images) = await ReadBrandingAsync(navigation);
		var asset = kind == SchoolIdentityAssetKind.Logo ? images.Logo : images.Banner;
		if (asset == null) return null;
		if (asset.TenantId != CurrentTenant.Id || asset.Kind != kind) throw new AbpAuthorizationException();
		var variant = navigation ? SchoolNavigationLogo.Variant : "";
		var tag = $"\"{CurrentTenant.Id:N}-{asset.Id:N}{variant}\"";
		if (ifNoneMatch?.Split(',').Select(value => value.Trim()).Any(value => value == "*" || value == tag || value == "W/" + tag) == true)
			return new() { ContentType = asset.ContentType, EntityTag = tag, NotModified = true };
		// Uploaded assets are immutable; replacing an image creates a new asset ID.
		var token = LazyServiceProvider.LazyGetRequiredService<ICancellationTokenProvider>().Token;
		var content = navigation
			? await brandingReader.ReadLogoContentAsync(asset, token)
			: await blobs.Value.GetAllBytesAsync(asset.BlobName, token);
		return new() { Content = content, ContentType = asset.ContentType, EntityTag = tag };
	}

	public async Task<SchoolIdentityAssetDownloadDto> PreviewAsync(SchoolIdentityPreviewDto input)
	{
		await AuthorizationService.CheckAsync(SchoolIdentityPermissions.View);
		var year = await access.EnsureAsync(input.BoardId, input.MediumId, organizationId: input.OrganizationId);
		var signature = await permissionChecker.Value.IsGrantedAsync(SchoolIdentityPermissions.AccessSignature);
		SchoolIdentityChoices? draft = null;
		if (input.Choices != null)
		{
			await AuthorizationService.CheckAsync(input.BoardId.HasValue ? SchoolIdentityPermissions.ManageOverrides : SchoolIdentityPermissions.ManageDefaults);
			await access.EnsureAsync(input.BoardId, input.MediumId, manage: true, organizationId: input.OrganizationId);
			var original = (await reader.Value.FindAsync(input.BoardId, input.MediumId, input.OrganizationId))?.Choices ?? new();
			if (input.Choices.Signature != null && !signature) throw new AbpAuthorizationException();
			draft = await PrepareChoicesAsync(input.Choices, original);
			await RetainAssetsAsync(draft, original, retain: false);
		}
		var profile = await reader.Value.ReadAsync(input.BoardId, input.MediumId, year, signature, draft, input.OrganizationId);
		var snapshot = SchoolIdentityDocumentService.Snapshot(profile, CurrentTenant.Id!.Value);
		var images = await documents.Value.LoadAsync(snapshot);
		return new() { Content = SchoolIdentityPreviewRenderer.Render(CurrentTenant.Name ?? "School", profile, images),
			ContentType = "application/pdf", FileName = "school-identity-preview.pdf" };
	}
}
