using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Castle.DynamicProxy;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.EntityFrameworkCore.Configurations.Standards;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.TenantSettings.Standards;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Domain.Repositories.EntityFrameworkCore;
using Volo.Abp.EntityFrameworkCore.DependencyInjection;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.Identity;
using Volo.Abp.Identity.EntityFrameworkCore;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.Infrastructure.Safety;

[Collection(ApiTestCollection.Name)]
public class RepositoryRegistration_Tests(ShikshaMitraApiTestFactory factory)
{
	[Fact]
	public void Prepared_defaults_match_ABP_in_order_lifetime_overrides_and_activation_callbacks()
	{
		var reference = ExistingServices();
		var prepared = ExistingServices();
		reference.AddAbpDbContext<ShikshaMitraDbContext>(options =>
		{
			options.AddDefaultRepositories(includeAllEntities: true);
			Configure(options);
		});
		DefaultRepositoryRegistration.AddMainDbContext(prepared, new DefaultRepositoryRegistration(), Configure);

		Assert.Equal(Describe(reference), Describe(prepared));
		Assert.Single(prepared, d => d.ServiceType == typeof(IRepository<EmployeeExitCorrection, Guid>));
		Assert.Equal(2, prepared.Count(d => d.ServiceType == typeof(IReadOnlyRepository<EmployeeExitCorrection, Guid>)));

		static void Configure(IAbpDbContextRegistrationOptionsBuilder options) =>
			options.AddRepository<Standard, EfCoreStandardRepository>();

		static IServiceCollection ExistingServices()
		{
			var services = new ServiceCollection();
			services.AddTransient<IRepository<EmployeeExitCorrection, Guid>>(_ => throw new InvalidOperationException());
			services.AddKeyedTransient<IReadOnlyRepository<EmployeeExitCorrection, Guid>>("other", (_, _) => throw new InvalidOperationException());
			services.AddTransient<IRepository<Standard, Guid>>(_ => throw new InvalidOperationException());
			return services;
		}

		static (Type Service, object? Key, Type? Implementation, ServiceLifetime Lifetime, int Activations)[] Describe(IServiceCollection services)
		{
			var actions = services.GetServiceActivatedActionList().ToLookup(x => x.Key);
			return services.Select(d => (d.ServiceType, d.ServiceKey, d.ImplementationType, d.Lifetime, actions[d].Count())).ToArray();
		}
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task Business_joins_use_one_context_while_identity_stores_use_authentication(bool readOnly)
	{
		using var scope = factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		using var read = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: false);
		var identity = await services.GetRequiredService<IDbContextProvider<IIdentityDbContext>>().GetDbContextAsync();
		Assert.IsType<AuthenticationDbContext>(identity);

		var users = readOnly
			? await services.GetRequiredService<IReadOnlyRepository<IdentityUser, Guid>>().GetQueryableAsync()
			: await services.GetRequiredService<IRepository<IdentityUser, Guid>>().GetQueryableAsync();
		var roles = readOnly
			? await services.GetRequiredService<IReadOnlyRepository<IdentityRole, Guid>>().GetQueryableAsync()
			: await services.GetRequiredService<IRepository<IdentityRole, Guid>>().GetQueryableAsync();
		var employees = await services.GetRequiredService<IEmployeeRepository>().GetQueryableAsync();
		var staffMembers = from employee in employees
						   join user in users on employee.UserId equals user.Id
						   from membership in user.Roles
						   join role in roles on membership.RoleId equals role.Id
						   select new { employee.Id, role.Name };
		_ = await staffMembers.Take(1).ToListAsync();
	}

	[Fact]
	public void Read_only_and_writable_repositories_retain_separate_tracking_and_interceptors()
	{
		using var scope = factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		var read = services.GetRequiredService<IReadOnlyRepository<EmployeeExitCorrection, Guid>>();
		var write = services.GetRequiredService<IRepository<EmployeeExitCorrection, Guid>>();
		Assert.False(((IRepository) read).IsChangeTrackingEnabled);
		Assert.Null(write.IsChangeTrackingEnabled);
		Assert.NotSame(write, services.GetRequiredService<IRepository<EmployeeExitCorrection, Guid>>());
		foreach (var alias in new object[] { read, write })
		{
			var proxy = Assert.IsAssignableFrom<IProxyTargetAccessor>(alias);
			Assert.NotEmpty(proxy.GetInterceptors());
			Assert.IsType<EfCoreRepository<ShikshaMitraDbContext, EmployeeExitCorrection, Guid>>(proxy.DynProxyGetTarget());
		}

		var standard = services.GetRequiredService<IRepository<Standard, Guid>>();
		Assert.IsType<EfCoreStandardRepository>(Assert.IsAssignableFrom<IProxyTargetAccessor>(standard).DynProxyGetTarget());
	}
}