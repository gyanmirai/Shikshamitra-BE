using System;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ShikshaMitra.EntityFrameworkCore.TenantSettings.SchoolIdentity;
using ShikshaMitra.TenantSettings.SchoolIdentity;
using Xunit;

namespace ShikshaMitra.EntityFrameworkCore;

public class SchoolBrandingModel_Tests
{
	[Fact]
	public void Header_uses_the_same_columns_and_filters_as_the_school_identity_editor()
	{
		ShikshaMitraEfCoreEntityExtensionMappings.Configure();
		using var branding = new SchoolBrandingDbContext(Options<SchoolBrandingDbContext>());
		using var main = new ShikshaMitraDbContext(Options<ShikshaMitraDbContext>());
		Assert.NotNull(branding.Model.FindEntityType(typeof(SchoolIdentityProfile)));
		Assert.NotNull(branding.Model.FindEntityType(typeof(SchoolIdentityAsset)));
		Assert.Null(branding.Model.FindEntityType(typeof(SchoolIdentityRevision)));
		EmployeeDirectoryModel_Tests.VerifyMappings(main.Model, branding.Model,
			"TenantSettings.SchoolIdentity." + nameof(SchoolBrandingDbContext));
	}

	[Fact]
	public async Task Header_cannot_change_school_defaults()
	{
		using var db = new SchoolBrandingDbContext(Options<SchoolBrandingDbContext>());
		Assert.Equal(0, await db.SaveChangesAsync());
		db.ChangeTracker.AutoDetectChangesEnabled = false;
		var profile = new SchoolIdentityProfile(Guid.NewGuid(), Guid.NewGuid());
		db.Attach(profile);
		profile.Replace(new(), profile.ConcurrencyStamp);
		Assert.Throws<NotSupportedException>(() => db.SaveChanges());
		await Assert.ThrowsAsync<NotSupportedException>(() => db.SaveChangesAsync());
	}

	private static DbContextOptions<T> Options<T>() where T : DbContext => new DbContextOptionsBuilder<T>().UseNpgsql().Options;
}
