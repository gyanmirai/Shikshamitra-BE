using System;
using System.Reflection;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenIddict.Abstractions;
using OpenIddict.Server;
using OpenIddict.Server.AspNetCore;
using ShikshaMitra.Controllers;
using ShikshaMitra.Controllers.HR.Employees;
using ShikshaMitra.EntityFrameworkCore;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.Uow;
using Volo.Abp.Identity;
using Xunit;

namespace ShikshaMitra.Middleware;

[Collection(ApiTestCollection.Name)]
public class RequestWriteGuard_Tests(ShikshaMitraApiTestFactory factory)
{
	[Theory]
	[InlineData(null)]
	[InlineData(nameof(EmployeesController.GetAllEmployeesAsync))]
	[InlineData(nameof(EmployeesController.GetEmployeeOptionsAsync))]
	public async Task Password_grant_and_directory_actions_cannot_change_roles_in_either_store(string? method)
	{
		var context = new DefaultHttpContext();
		if (method == null)
		{
			context.Features.Set(new OpenIddictServerAspNetCoreFeature
			{
				Transaction = new OpenIddictServerTransaction
				{
					Request = new OpenIddictRequest { GrantType = OpenIddictConstants.GrantTypes.Password }
				}
			});
		}
		else
		{
			var attribute = typeof(EmployeesController).GetMethod(method)!.GetCustomAttribute<ReadOnlyOperationAttribute>();
			Assert.NotNull(attribute);
			context.SetEndpoint(new Endpoint(null, new EndpointMetadataCollection(attribute), method));
		}

		using var scope = factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		var accessor = services.GetRequiredService<IHttpContextAccessor>();
		var original = accessor.HttpContext;
		try
		{
			accessor.HttpContext = context;
			using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			var identity = await services.GetRequiredService<IDbContextProvider<AuthenticationDbContext>>().GetDbContextAsync();
			var main = await services.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
			foreach (DbContext db in new DbContext[] { identity, main })
			{
				db.ChangeTracker.AutoDetectChangesEnabled = false;
				var role = new IdentityRole(Guid.NewGuid(), "reader", Guid.NewGuid());
				db.Attach(role);
				db.Entry(role).Property(x => x.Name).CurrentValue = "changed";
				Assert.Throws<NotSupportedException>(() => db.SaveChanges());
				await Assert.ThrowsAsync<NotSupportedException>(() => db.SaveChangesAsync());
			}
		}
		finally
		{
			accessor.HttpContext = original;
		}
	}
}