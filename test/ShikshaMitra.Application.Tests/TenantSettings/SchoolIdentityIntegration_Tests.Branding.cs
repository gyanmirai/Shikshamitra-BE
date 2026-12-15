using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.Application.Finance.Fees.Receipts;
using ShikshaMitra.Finance.Reports;
using ShikshaMitra.TenantSettings.SchoolIdentity;
using Shouldly;
using Volo.Abp.BlobStoring;
using Volo.Abp.Data;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.TenantManagement;
using Xunit;

namespace ShikshaMitra.TenantSettings;

public partial class SchoolIdentityIntegration_Tests
{
	[Fact]
	public Task Shared_branding_reads_persisted_school_identity_and_legacy_location_text() => RunAsync(async (_, _) =>
	{
		var tenants = GetRequiredService<ITenantRepository>();
		var tenant = await tenants.InsertAsync(await GetRequiredService<TenantManager>().CreateAsync($"branding-{Guid.NewGuid():N}"), true);
		using var school = GetRequiredService<ICurrentTenant>().Change(tenant.Id);
		tenant.SetProperty("InstituteName", "  Sample School  ");
		tenant.SetProperty("Address1", "School Road");
		tenant.SetProperty("Address2", "");
		tenant.SetProperty("City", new { name = "Surat" });
		tenant.SetProperty("State", new { Name = "Gujarat" });
		tenant.SetProperty("PostalCode", "395001");
		tenant.SetProperty("Country", new { label = "India" });
		tenant.SetProperty("ContactNumber", " 9876543210 ");
		tenant.SetProperty("Email", " office@example.test ");
		tenant.SetProperty("Website", " https://school.example.test ");
		await tenants.UpdateAsync(tenant, true);

		var result = await Service.GetBrandingAsync();
		result.SchoolName.ShouldBe("Sample School");
		result.AddressLines.ShouldBe(new[] { "School Road", "Surat, Gujarat 395001", "India" });
		result.Logo.ShouldBeNull();
		result.Banner.ShouldBeNull();
		var json = JsonSerializer.SerializeToNode(result, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
		json["schoolPhone"]!.GetValue<string>().ShouldBe("9876543210");
		json["schoolEmail"]!.GetValue<string>().ShouldBe("office@example.test");
		json["schoolWebsite"]!.GetValue<string>().ShouldBe("https://school.example.test");

		var receiptHeader = await GetRequiredService<IReceiptSchoolIdentityReader>()
			.ReadAsync(null, null, null, null);
		receiptHeader.Name.ShouldBe("Sample School");
		receiptHeader.Address.ShouldBe("School Road, Surat, Gujarat, 395001, India");
		receiptHeader.Logo.ShouldBeNull();

		var logoId = Guid.NewGuid();
		var blobName = $"test-school-logo/{logoId:N}.png";
		await GetRequiredService<IBlobContainer>().SaveAsync(blobName, Png);
		var logo = new SchoolIdentityAsset(logoId, tenant.Id, SchoolIdentityAssetKind.Logo,
			blobName, "logo.png", "image/png", Png.Length, 1400, 300, null, null);
		logo.Retain();
		await GetRequiredService<IRepository<SchoolIdentityAsset, Guid>>().InsertAsync(logo, true);
		var profile = new SchoolIdentityProfile(Guid.NewGuid(), tenant.Id);
		profile.Replace(new() { Logo = new() { Mode = SchoolIdentityAssetMode.Custom, AssetId = logoId } },
			profile.ConcurrencyStamp);
		await GetRequiredService<IRepository<SchoolIdentityProfile, Guid>>().InsertAsync(profile, true);
		(await GetRequiredService<IReceiptSchoolIdentityReader>().ReadAsync(null, null, null, null))
			.Logo.ShouldBe(Png);

		var reportBranding = GetRequiredService<FinanceReportBrandingReader>();
		var instituteHeader = await reportBranding.ReadAsync(tenant.Id, null);
		instituteHeader!.Institute.SchoolName.ShouldBe("Sample School");
		instituteHeader.Institute.AddressLines.ShouldBe(result.AddressLines);
		instituteHeader.Institute.SchoolEmail.ShouldBe("office@example.test");
		instituteHeader.Logo.ShouldBe(Png);

		var year = Guid.NewGuid();
		var board = Guid.NewGuid();
		var medium = Guid.NewGuid();
		var organization = Guid.NewGuid();
		var organizationScope = new FinanceReportIdentityScope(year, board, medium, organization);
		var overrideBytes = Png.Append((byte)0).ToArray();
		var overrideId = Guid.NewGuid();
		var overrideBlob = $"test-school-logo/{overrideId:N}.png";
		await GetRequiredService<IBlobContainer>().SaveAsync(overrideBlob, overrideBytes);
		var overrideLogo = new SchoolIdentityAsset(overrideId, tenant.Id, SchoolIdentityAssetKind.Logo,
			overrideBlob, "organization.png", "image/png", overrideBytes.Length, 1400, 300, board, medium, organization);
		overrideLogo.Retain();
		await GetRequiredService<IRepository<SchoolIdentityAsset, Guid>>().InsertAsync(overrideLogo, true);
		var organizationProfile = new SchoolIdentityProfile(Guid.NewGuid(), tenant.Id, year, board, medium, organization);
		organizationProfile.Replace(new() { Logo = new() { Mode = SchoolIdentityAssetMode.Custom, AssetId = overrideId } },
			organizationProfile.ConcurrencyStamp);
		var profiles = GetRequiredService<IRepository<SchoolIdentityProfile, Guid>>();
		await profiles.InsertAsync(organizationProfile, true);
		(await reportBranding.ReadAsync(tenant.Id, organizationScope))!.Logo.ShouldBe(overrideBytes);
		await GetRequiredService<IBlobContainer>().DeleteAsync(overrideBlob);
		(await reportBranding.ReadAsync(tenant.Id, organizationScope))!.Logo.ShouldBeNull();
		organizationProfile.Replace(new() { Logo = new() { Mode = SchoolIdentityAssetMode.Hidden } },
			organizationProfile.ConcurrencyStamp);
		await profiles.UpdateAsync(organizationProfile, true);
		(await reportBranding.ReadAsync(tenant.Id, organizationScope))!.Logo.ShouldBeNull();
	});

	[Fact]
	public Task Shared_branding_does_not_invent_missing_school_address() => RunAsync(async (_, _) =>
	{
		var tenants = GetRequiredService<ITenantRepository>();
		var tenant = await tenants.InsertAsync(await GetRequiredService<TenantManager>().CreateAsync($"branding-{Guid.NewGuid():N}"), true);
		using var school = GetRequiredService<ICurrentTenant>().Change(tenant.Id);
		tenant.ExtraProperties.Clear();
		await tenants.UpdateAsync(tenant, true);

		var result = await Service.GetBrandingAsync();
		result.SchoolName.ShouldBe(tenant.Name);
		result.AddressLines.ShouldBeEmpty();
		var json = JsonSerializer.SerializeToNode(result, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
		json["schoolPhone"]!.GetValue<string>().ShouldBeEmpty();
		json["schoolEmail"]!.GetValue<string>().ShouldBeEmpty();
		json["schoolWebsite"]!.GetValue<string>().ShouldBeEmpty();
	});
}
