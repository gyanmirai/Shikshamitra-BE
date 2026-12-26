using System;
using System.Collections.Generic;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.Extensions;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Xunit;

namespace ShikshaMitra.Infrastructure.Safety;

[Collection(ApiTestCollection.Name)]
public class ApplicationServiceDiscovery_Tests(ShikshaMitraApiTestFactory factory)
{
	[Fact]
	public void Host_uses_the_framework_registrar_on_one_processor()
	{
		var services = factory.Services.GetRequiredService<IAbpApplication>().Services;
		var registrar = Assert.Single(services.GetConventionalRegistrars(),
			item => item.GetType() == typeof(DefaultConventionalRegistrar) || item is ApplicationServiceDiscovery);
		if (Environment.ProcessorCount == 1)
			Assert.IsType<DefaultConventionalRegistrar>(registrar);
		else
			Assert.IsType<ApplicationServiceDiscovery>(registrar);
	}

	[Fact]
	public void Discovery_preserves_service_exposure_and_descriptor_order()
	{
		var expected = new DefaultConventionalRegistrar();
		var actual = new ApplicationServiceDiscovery();
		Type[] modules =
		[
			typeof(ShikshaMitraApplicationContractsModule),
			typeof(ShikshaMitraDomainModule),
			typeof(ShikshaMitraApplicationModule),
			typeof(ShikshaMitraEntityFrameworkCoreModule),
			typeof(ShikshaMitraHttpApiModule)
		];

		foreach (var module in modules)
		{
			var callbacks = new List<Type>();
			var control = Register(expected, module, callbacks);
			var observed = new List<Type>();
			var candidate = Register(actual, module, observed);
			Assert.Equal(callbacks, observed);
			Assert.Equal(control.Count, candidate.Count);
			for (var i = 0; i < control.Count; i++)
			{
				var before = control[i];
				var after = candidate[i];
				Assert.Equal(before.ServiceType, after.ServiceType);
				Assert.Equal(before.ServiceKey, after.ServiceKey);
				Assert.Equal(before.Lifetime, after.Lifetime);
				if (before.IsKeyedService)
				{
					Assert.Equal(before.KeyedImplementationType, after.KeyedImplementationType);
					Assert.Equal(before.KeyedImplementationFactory?.Method, after.KeyedImplementationFactory?.Method);
				}
				else
				{
					Assert.Equal(before.ImplementationType, after.ImplementationType);
					Assert.Equal(before.ImplementationFactory?.Method, after.ImplementationFactory?.Method);
				}
			}
		}
	}

	private static ServiceCollection Register(DefaultConventionalRegistrar registrar, Type module, List<Type> callbacks)
	{
		var services = new ServiceCollection();
		services.OnExposing(context => callbacks.Add(context.ImplementationType));
		registrar.AddAssembly(services, module.Assembly);
		return services;
	}
}
