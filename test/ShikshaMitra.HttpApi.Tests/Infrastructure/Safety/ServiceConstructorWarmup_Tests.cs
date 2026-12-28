using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Autofac;
using Autofac.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Diagnostics;
using Xunit;

namespace ShikshaMitra.Infrastructure.Safety;

public class ServiceConstructorWarmup_Tests
{
	[Fact]
	public async Task Preparation_never_activates_dependencies_or_changes_the_scoped_registration()
	{
		var calls = 0;
		var services = new ServiceCollection();
		services.AddSingleton(_ =>
		{
			calls++;
			return new Dependency();
		});
		services.AddScoped<Reader>();
		services.AddTransient(typeof(IList<>), typeof(List<>));
		services.AddKeyedTransient<Reader>("alternate");

		var warmup = ServiceConstructorWarmup.StartAsync(services);
		var builder = new ContainerBuilder();
		// Use Autofac's descriptor overload. ABP's IServiceCollection overload requires a module host.
		builder.Populate(services.AsEnumerable());
		await using var container = builder.Build();
		await warmup;
		Assert.Equal(0, calls);

		await using var scope = container.BeginLifetimeScope();
		var reader = scope.Resolve<Reader>();
		Assert.Same(reader, scope.Resolve<Reader>());
		Assert.Same(reader.Dependency, scope.ResolveKeyed<Reader>("alternate").Dependency);
		Assert.Empty(scope.Resolve<IList<int>>());
		Assert.Equal(1, calls);
	}

	private sealed class Dependency;

	private sealed class Reader(Dependency dependency)
	{
		public Dependency Dependency { get; } = dependency;
	}
}
