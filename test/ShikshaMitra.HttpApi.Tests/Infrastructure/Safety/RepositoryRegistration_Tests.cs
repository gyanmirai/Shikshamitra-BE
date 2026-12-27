using System;
using System.Linq;
using Castle.DynamicProxy;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.EntityFrameworkCore.Configurations.Standards;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.TenantSettings.Standards;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Domain.Repositories.EntityFrameworkCore;
using Volo.Abp.EntityFrameworkCore.DependencyInjection;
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