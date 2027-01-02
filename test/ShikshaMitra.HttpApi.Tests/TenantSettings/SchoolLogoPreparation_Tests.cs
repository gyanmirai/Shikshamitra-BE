using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using NSubstitute;
using ShikshaMitra.EntityFrameworkCore.TenantSettings.SchoolIdentity;
using Volo.Abp;
using Volo.Abp.BlobStoring.Database.EntityFrameworkCore;
using Volo.Abp.Data;
using Volo.Abp.DependencyInjection;
using Volo.Abp.MultiTenancy;
using Xunit;

namespace ShikshaMitra.TenantSettings;

public class SchoolLogoPreparation_Tests
{
	[Fact]
	public async Task Logo_preparation_translates_both_plans_without_a_connection_or_school()
	{
		var compilations = 0;
		DbContextOptions<T> Options<T>() where T : DbContext => new DbContextOptionsBuilder<T>()
			.UseNpgsql().EnableServiceProviderCaching(false)
			.LogTo((id, _) => id == CoreEventId.QueryCompilationStarting || id == RelationalEventId.ConnectionOpening ||
				id == RelationalEventId.CommandExecuting, data =>
			{
				Assert.Equal(CoreEventId.QueryCompilationStarting, data.EventId);
				compilations++;
			}).Options;
		await using var branding = new SchoolBrandingDbContext(Options<SchoolBrandingDbContext>());
		await using var storage = new BlobStoringDbContext(Options<BlobStoringDbContext>());
		_ = branding.Model.GetRelationalModel();
		_ = storage.Model.GetRelationalModel();
		var provider = Substitute.For<IAbpLazyServiceProvider>();
		var filters = Substitute.For<IDataFilter>();
		filters.IsEnabled<ISoftDelete>().Returns(true);
		filters.IsEnabled<IMultiTenant>().Returns(true);
		var tenant = Substitute.For<ICurrentTenant>();
		provider.LazyGetRequiredService<IDataFilter>().Returns(filters);
		provider.LazyGetRequiredService<ICurrentTenant>().Returns(tenant);
		branding.LazyServiceProvider = storage.LazyServiceProvider = provider;

		await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
			EfCoreSchoolBrandingReader.PrepareNavigationAsync(branding, storage, new CancellationToken(true)).AsTask());
		Assert.Equal(0, compilations);
		await EfCoreSchoolBrandingReader.PrepareNavigationAsync(branding, storage, default);
		Assert.Equal(2, compilations);
		tenant.Id.Returns(Guid.NewGuid());
		await EfCoreSchoolBrandingReader.PrepareNavigationAsync(branding, storage, default);
		Assert.Equal(2, compilations);
		Assert.Empty(branding.ChangeTracker.Entries());
		Assert.Empty(storage.ChangeTracker.Entries());
	}
}
