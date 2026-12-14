using System;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.TenantSettings.SchoolIdentity;
using Shouldly;
using Volo.Abp.AuditLogging;
using Volo.Abp.Auditing;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.TenantSettings;

[Trait("Module", "TenantSettings"), Trait("Tier", "Critical")]
public class SchoolIdentityUploadAuditApi_Tests(SchoolIdentityUploadAuditApiFactory factory)
	: IClassFixture<SchoolIdentityUploadAuditApiFactory>
{
	private const string Route = "/api/institute-setup/school-identity/assets";

	[Fact]
	public async Task Signature_upload_records_audit_metadata_without_the_uploaded_file()
	{
		using var client = factory.CreateClient();
		await factory.SeedStageAsync();
		var png = SchoolIdentityTestImage.Png(48, 48);
		var fileName = $"synthetic-private-upload-{Guid.NewGuid():N}.png";
		using var form = new MultipartFormDataContent();
		form.Add(new StringContent("2"), "kind");
		var file = new ByteArrayContent(png);
		file.Headers.ContentType = new("image/png");
		form.Add(file, "file", fileName);
		using var uploaded = await client.PostAsync(Route, form);
		uploaded.EnsureSuccessStatusCode();
		var asset = (await uploaded.Content.ReadFromJsonAsync<SchoolIdentityAssetDto>())!;
		(await client.GetByteArrayAsync($"{Route}/{asset.Id}")).ShouldBe(png);

		using var scope = factory.Services.CreateScope();
		using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>()
			.Change(Guid.Parse(TestAuthHandler.TestTenantId));
		using var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		var db = await scope.ServiceProvider.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
		var audit = await db.Set<AuditLog>().AsNoTracking().Include(log => log.Actions)
			.Include(log => log.EntityChanges).ThenInclude(change => change.PropertyChanges)
			.SingleAsync(log => log.Url == Route && log.HttpMethod == "POST");
		audit.Actions.ShouldContain(action => action.MethodName == "UploadAsync");
		var stored = JsonSerializer.Serialize(audit);
		stored.Contains(Convert.ToBase64String(png).TrimEnd('='), StringComparison.Ordinal).ShouldBeFalse();
		stored.Contains(fileName, StringComparison.Ordinal).ShouldBeFalse();
	}
}

public class SchoolIdentityUploadAuditApiFactory : InstituteFieldFormattingApiFactory
{
	protected override void ConfigureWebHost(IWebHostBuilder builder)
	{
		base.ConfigureWebHost(builder);
		builder.ConfigureTestServices(services =>
		{
			services.PostConfigure<AbpAuditingOptions>(options => options.IsEnabled = true);
			services.PostConfigure<AbpUnitOfWorkDefaultOptions>(options => options.TransactionBehavior = UnitOfWorkTransactionBehavior.Disabled);
		});
	}
}
