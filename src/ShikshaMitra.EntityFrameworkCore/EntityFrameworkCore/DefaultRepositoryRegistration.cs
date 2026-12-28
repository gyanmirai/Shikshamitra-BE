using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Extensions.DependencyInjection;
using Volo.Abp.DependencyInjection;
using Volo.Abp.EntityFrameworkCore.DependencyInjection;

namespace ShikshaMitra.EntityFrameworkCore;

internal sealed class DefaultRepositoryRegistration
{
	private readonly ServiceDescriptor[] _descriptors;
	private readonly ServiceActivatedActionList _actions;

	public DefaultRepositoryRegistration()
	{
		// Let ABP close the repository types on an isolated collection. Never read
		// or mutate the host collection from the preparation thread.
		var services = new ServiceCollection();
		_actions = services.GetServiceActivatedActionList();
		var start = services.Count;
		var options = new AbpDbContextRegistrationOptions(typeof(ShikshaMitraDbContext), services);
		options.AddDefaultRepositories(includeAllEntities: true);
		new EfCoreRepositoryRegistrar(options).AddRepositories();
		_descriptors = services.Skip(start).ToArray();
	}

	public static void AddMainDbContext(IServiceCollection services, DefaultRepositoryRegistration? prepared,
		Action<IAbpDbContextRegistrationOptionsBuilder> configure)
	{
		AbpDbContextRegistrationOptions? registration = null;
		services.AddAbpDbContext<ShikshaMitraDbContext>(options =>
		{
			if (prepared is null)
				options.AddDefaultRepositories(includeAllEntities: true);
			else
				registration = (AbpDbContextRegistrationOptions) options;
			configure(options);
		});

		// ABP has now applied context replacements, entity options and custom repositories.
		if (prepared is not null && registration is not null)
			prepared.Apply(services, registration.CustomRepositories);
	}

	private void Apply(IServiceCollection services, IReadOnlyDictionary<Type, Type> custom)
	{
		// Match TryAdd for these unkeyed aliases without rescanning the host per alias.
		var present = services.Where(d => !d.IsKeyedService).Select(d => d.ServiceType).ToHashSet();
		var added = new HashSet<ServiceDescriptor>();
		foreach (var descriptor in _descriptors)
		{
			var service = descriptor.ServiceType;
			if (custom.ContainsKey(service.GenericTypeArguments[0]) || !present.Add(service))
				continue;

			services.Add(descriptor);
			added.Add(descriptor);
		}

		// ABP associates read-only tracking callbacks with the exact descriptor instance.
		services.GetServiceActivatedActionList().AddRange(_actions.Where(a => added.Contains(a.Key)));
	}
}