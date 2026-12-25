using System.Linq;
using Microsoft.EntityFrameworkCore;
using ShikshaMitra.EntityFrameworkCore.HostTenants;
using ShikshaMitra.HostTenants;
using Volo.Abp.Identity;
using Volo.Abp.TenantManagement;
using Xunit;

namespace ShikshaMitra.EntityFrameworkCore;

public class AccessReadModel_Tests
{
	[Fact]
	public void Access_model_uses_the_same_tables_and_only_the_four_session_columns()
	{
		ShikshaMitraEfCoreEntityExtensionMappings.Configure();
		using var main = new ShikshaMitraDbContext(new DbContextOptionsBuilder<ShikshaMitraDbContext>().UseNpgsql().Options);
		using var access = new AccessReadDbContext(new DbContextOptionsBuilder<AccessReadDbContext>().UseNpgsql().Options);
		var model = access.Model;
		var school = model.FindEntityType(typeof(Tenant))!;
		Assert.Equal(main.Model.FindEntityType(typeof(Tenant))!.GetTableName(), school.GetTableName());
		Assert.NotNull(school.FindProperty(HostTenantConsts.IsActiveProperty));
		Assert.NotNull(model.FindEntityType(typeof(TenantConnectionString)));
		Assert.Null(model.FindEntityType(typeof(IdentityUser)));

		var account = Assert.Single(model.GetEntityTypes(), e => e.GetViewName() != null);
		var user = main.Model.FindEntityType(typeof(IdentityUser))!;
		Assert.Equal(user.GetTableName(), account.GetViewName());
		Assert.Equal(user.GetSchema(), account.GetViewSchema());
		Assert.Equal(new[] { "Id", "IsActive", "IsDeleted", "TenantId" },
			account.GetProperties().Select(p => p.Name).Order());
		foreach (var property in account.GetProperties())
			Assert.Equal(user.FindProperty(property.Name)!.GetColumnName(), property.GetColumnName());
	}
}
