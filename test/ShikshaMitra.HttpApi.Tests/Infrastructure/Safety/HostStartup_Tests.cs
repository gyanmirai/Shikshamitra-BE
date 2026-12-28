using System;
using System.Linq;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Extensions;
using Volo.Abp;
using Volo.Abp.Auditing;
using Volo.Abp.Authorization;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.ChangeTracking;
using Volo.Abp.Features;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.Infrastructure.Safety;

[Collection(ApiTestCollection.Name)]
public class HostStartup_Tests(ShikshaMitraApiTestFactory factory)
{
	[Fact]
	public void Repeated_service_registrations_keep_the_original_ABP_interceptor_order()
	{
		var services = factory.Services.GetRequiredService<IAbpApplication>().Services;
		var known = new ServiceRegistrationActionList
		{
			AuthorizationInterceptorRegistrar.RegisterIfNeeded,
			AuditingInterceptorRegistrar.RegisterIfNeeded,
			UnitOfWorkInterceptorRegistrar.RegisterIfNeeded,
			FeatureInterceptorRegistrar.RegisterIfNeeded,
			ChangeTrackingInterceptorRegistrar.RegisterIfNeeded
		};
		var actions = new ServiceRegistrationActionList();
		actions.AddRange(services.GetRegistrationActionList().Where(known.Contains));
		Assert.Equal(known.Count, actions.Count);
		var original = actions.ToArray();
		var repeated = services.Where(s => !s.IsKeyedService && s.ImplementationType != null)
			.GroupBy(s => s.ImplementationType!).Where(group => group.Count() > 1).ToArray();
		Assert.NotEmpty(repeated);

		using (new ServiceInterceptorCache(actions))
		{
			Assert.DoesNotContain(actions, known.Contains);
			foreach (var group in repeated)
				foreach (var descriptor in group)
				{
					var expected = new OnServiceRegistredContext(descriptor.ServiceType, group.Key);
					var actual = new OnServiceRegistredContext(descriptor.ServiceType, group.Key);
					foreach (var register in original) register(expected);
					foreach (var register in actions) register(actual);
					Assert.Equal(expected.Interceptors.ToArray(), actual.Interceptors.ToArray());
				}
		}
		Assert.Equal(original, actions.ToArray());
	}

	[Fact]
	public void Custom_callbacks_run_for_every_descriptor_and_preexisting_interceptors_are_not_duplicated()
	{
		var calls = 0;
		var actions = new ServiceRegistrationActionList
		{
			context =>
			{
				if (++calls == 1) context.Interceptors.Add(typeof(AuthorizationInterceptor));
			},
			AuthorizationInterceptorRegistrar.RegisterIfNeeded
		};
		using var cache = new ServiceInterceptorCache(actions);
		foreach (var key in new object?[] { null, null, null, "alternate" })
		{
			var context = new OnServiceRegistredContext(typeof(ProtectedService), typeof(ProtectedService), key);
			foreach (var register in actions) register(context);
			Assert.Equal(typeof(AuthorizationInterceptor), Assert.Single(context.Interceptors));
		}
		Assert.Equal(4, calls);
	}

	[Microsoft.AspNetCore.Authorization.Authorize]
	private sealed class ProtectedService;
}