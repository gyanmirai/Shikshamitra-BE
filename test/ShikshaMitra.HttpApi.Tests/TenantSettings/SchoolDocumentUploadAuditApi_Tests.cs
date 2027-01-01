using System;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.TenantSettings.SchoolDocuments;
using Shouldly;
using Volo.Abp.AuditLogging;
using Volo.Abp.Auditing;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.TenantSettings;

[Trait("Module", "TenantSettings"), Trait("Tier", "Critical")]
public class SchoolDocumentUploadAuditApi_Tests(SchoolDocumentUploadAuditApiFactory factory)
	: IClassFixture<SchoolDocumentUploadAuditApiFactory>
{
	private const string Route = "/api/institute-setup/school-documents";
	// The PNG magic bytes and IHDR prefix encode without JSON-sensitive base64 characters.
	private const string PngAuditSignature = "iVBORw0KGgoAAAANSUhEUg";

	[Fact]
	public async Task Multipart_create_and_update_record_audit_activity_without_attachment_bytes()
	{
		var tenantId = Guid.NewGuid();
		await factory.SeedTenantAsync(tenantId);
		using var client = factory.CreateClient();
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestTenantIdHeader, tenantId.ToString());

		var originalBytes = SchoolIdentityTestImage.Png(32, 64);
		using var originalForm = AttachmentForm("Original document", "original.png", originalBytes);
		using var created = await client.PostAsync(Route, originalForm);
		created.EnsureSuccessStatusCode();
		var document = (await created.Content.ReadFromJsonAsync<SchoolDocumentDto>())!;
		var documentRoute = $"{Route}/{document.Id}";

		var newBytes = SchoolIdentityTestImage.Png(48, 48);
		using var updateForm = AttachmentForm("Revised document", "revised.png", newBytes);
		updateForm.Add(new StringContent(document.ConcurrencyStamp), "concurrencyStamp");
		updateForm.Add(new StringContent(document.Files.Single().Id.ToString()), "retainedFileIds");
		using var updated = await client.PutAsync(documentRoute, updateForm);
		updated.EnsureSuccessStatusCode();
		var revised = (await updated.Content.ReadFromJsonAsync<SchoolDocumentDto>())!;
		var revisedFile = revised.Files.Single(file => file.FileName == "revised.png");
		using var downloaded = await client.GetAsync($"{documentRoute}/files/{revisedFile.Id}?download=true");
		downloaded.EnsureSuccessStatusCode();
		(await downloaded.Content.ReadAsByteArrayAsync()).ShouldBe(newBytes);
		downloaded.Headers.CacheControl!.Private.ShouldBeTrue();
		downloaded.Headers.CacheControl.NoStore.ShouldBeTrue();

		using var scope = factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
		using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		var db = await services.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
		var downloadPath = $"{documentRoute}/files/{revisedFile.Id}";
		var access = await db.Set<AuditLog>().AsNoTracking().Include(log => log.Actions)
			.SingleAsync(log => log.HttpMethod == "GET" && log.Url!.StartsWith(downloadPath));
		access.TenantId.ShouldBe(tenantId);
		access.UserId.ShouldNotBeNull();
		access.HttpStatusCode.ShouldBe(200);
		access.Url.ShouldBe(downloadPath);
		access.Actions.ShouldContain(action => action.MethodName == "FileAsync");
		access.Actions.ShouldAllBe(action => action.Parameters == "{}");
		var audit = await db.Set<AuditLog>().AsNoTracking()
			.Include(log => log.Actions).Include(log => log.EntityChanges).ThenInclude(change => change.PropertyChanges)
			.Where(log => (log.Url == Route && log.HttpMethod == "POST") ||
				(log.Url == documentRoute && log.HttpMethod == "PUT"))
			.ToListAsync();
		audit.Count.ShouldBe(2);
		audit.Single(log => log.HttpMethod == "POST").Actions.ShouldContain(action => action.MethodName == "CreateAsync");
		audit.Single(log => log.HttpMethod == "PUT").Actions.ShouldContain(action => action.MethodName == "UpdateAsync");
		audit.ShouldAllBe(log => log.EntityChanges.Any());

		foreach (var bytes in new[] { originalBytes, newBytes })
			Convert.ToBase64String(bytes).StartsWith(PngAuditSignature, StringComparison.Ordinal).ShouldBeTrue();
		var actionValues = audit.SelectMany(log => log.Actions).Select(action => action.Parameters);
		var entityValues = audit.SelectMany(log => log.EntityChanges).SelectMany(change => change.PropertyChanges)
			.SelectMany(change => new[] { change.OriginalValue, change.NewValue });
		actionValues.Concat(entityValues)
			.Any(value => value?.Contains(PngAuditSignature, StringComparison.Ordinal) == true).ShouldBeFalse();
	}

	private static MultipartFormDataContent AttachmentForm(string name, string fileName, byte[] bytes)
	{
		var form = new MultipartFormDataContent();
		form.Add(new StringContent(name), "name");
		form.Add(new StringContent("0"), "category");
		var file = new ByteArrayContent(bytes);
		file.Headers.ContentType = new("image/png");
		form.Add(file, "files", fileName);
		return form;
	}
}

public class SchoolDocumentUploadAuditApiFactory : SchoolDocumentsTestFactory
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
