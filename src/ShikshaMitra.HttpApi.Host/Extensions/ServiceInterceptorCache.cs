using System;
using System.Collections.Generic;
using System.Linq;
using Volo.Abp.Auditing;
using Volo.Abp.Authorization;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.ChangeTracking;
using Volo.Abp.Features;
using Volo.Abp.Uow;

namespace ShikshaMitra.Extensions;

/// <summary>Shares type inspection across aliases during a single Autofac build.</summary>
public sealed class ServiceInterceptorCache : IDisposable
{
	private readonly ServiceRegistrationActionList _actions;
	private readonly List<(int Index, Action<IOnServiceRegistredContext> Original)> _replaced = [];

	public ServiceInterceptorCache(ServiceRegistrationActionList actions)
	{
		_actions = actions;
		// These ABP registrars each inspect only ImplementationType and TryAdd one
		// interceptor. Other callbacks can depend on the descriptor or have side effects.
		Action<IOnServiceRegistredContext>[] typeChecks =
		[
			AuthorizationInterceptorRegistrar.RegisterIfNeeded,
			AuditingInterceptorRegistrar.RegisterIfNeeded,
			UnitOfWorkInterceptorRegistrar.RegisterIfNeeded,
			FeatureInterceptorRegistrar.RegisterIfNeeded,
			ChangeTrackingInterceptorRegistrar.RegisterIfNeeded
		];

		for (var i = 0; i < actions.Count; i++)
		{
			if (!typeChecks.Contains(actions[i])) continue;
			_replaced.Add((i, actions[i]));
			actions[i] = CacheByImplementation(actions[i]);
		}
	}

	private static Action<IOnServiceRegistredContext> CacheByImplementation(Action<IOnServiceRegistredContext> register)
	{
		// Autofac visits the descriptors sequentially. Store only interceptor types,
		// never instances, policies, user information or authorization results.
		var decisions = new Dictionary<Type, Type?>();
		return context =>
		{
			if (context.ServiceKey != null || context is not OnServiceRegistredContext registration)
			{
				register(context);
				return;
			}

			var type = context.ImplementationType;
			if (!decisions.TryGetValue(type, out var interceptor))
			{
				// Inspect with an empty list even if an earlier callback already added it.
				var probe = new OnServiceRegistredContext(registration.ServiceType, type);
				register(probe);
				interceptor = probe.Interceptors.SingleOrDefault();
				decisions.Add(type, interceptor);
			}

			if (interceptor != null && !context.Interceptors.Contains(interceptor))
				context.Interceptors.Add(interceptor);
		};
	}

	public void Dispose()
	{
		foreach (var (index, original) in _replaced)
			_actions[index] = original;
	}
}