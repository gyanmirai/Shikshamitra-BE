using System;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Castle.DynamicProxy;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.EntityFrameworkCore.Configurations.Standards;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.TenantSettings.Standards;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Domain.Repositories.EntityFrameworkCore;
using Volo.Abp.EntityFrameworkCore.DependencyInjection;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.Guids;
using Volo.Abp.Identity;
using Volo.Abp.Identity.EntityFrameworkCore;
using Volo.Abp.MultiTenancy;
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

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task Generic_identity_repositories_load_account_roles_and_role_claims(bool readOnly)
	{
		var schoolId = Guid.NewGuid();
		var role = new IdentityRole(Guid.NewGuid(), "Stage Reviewers", schoolId);
		role.AddClaim(SimpleGuidGenerator.Instance, new Claim("stage", "primary"));
		var account = new IdentityUser(Guid.NewGuid(), "stage-reviewer", "stage-reviewer@example.test", schoolId);
		account.AddRole(role.Id);
		await InSchoolAsync(async services =>
		{
			await services.GetRequiredService<IRepository<IdentityRole, Guid>>().InsertAsync(role, autoSave: true);
			return await services.GetRequiredService<IRepository<IdentityUser, Guid>>().InsertAsync(account, autoSave: true);
		});

		// Each read has its own context, so an earlier result cannot supply the details.
		AssertRole(await InSchoolAsync(services => Repository<IdentityUser>(services).FindAsync(account.Id)));
		AssertRole(await InSchoolAsync(services => Repository<IdentityUser>(services).GetAsync(account.Id)));
		AssertRole(Assert.Single(await InSchoolAsync(services =>
			Repository<IdentityUser>(services).GetListAsync(user => user.Id == account.Id, includeDetails: true))));
		AssertClaim(await InSchoolAsync(services => Repository<IdentityRole>(services).FindAsync(role.Id)));
		AssertClaim(await InSchoolAsync(services => Repository<IdentityRole>(services).GetAsync(role.Id)));
		AssertClaim(Assert.Single(await InSchoolAsync(services =>
			Repository<IdentityRole>(services).GetListAsync(item => item.Id == role.Id, includeDetails: true))));

		void AssertRole(IdentityUser? user) => Assert.Equal(role.Id, Assert.Single(Assert.IsType<IdentityUser>(user).Roles).RoleId);
		static void AssertClaim(IdentityRole? item) => Assert.Equal("primary", Assert.Single(Assert.IsType<IdentityRole>(item).Claims).ClaimValue);

		IReadOnlyRepository<TEntity, Guid> Repository<TEntity>(IServiceProvider services) where TEntity : class, IEntity<Guid> => readOnly
			? services.GetRequiredService<IReadOnlyRepository<TEntity, Guid>>()
			: services.GetRequiredService<IRepository<TEntity, Guid>>();

		async Task<T> InSchoolAsync<T>(Func<IServiceProvider, Task<T>> action)
		{
			using var scope = factory.Services.CreateScope();
			using var school = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(schoolId);
			using var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: false);
			var result = await action(scope.ServiceProvider);
			await unit.CompleteAsync();
			return result;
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