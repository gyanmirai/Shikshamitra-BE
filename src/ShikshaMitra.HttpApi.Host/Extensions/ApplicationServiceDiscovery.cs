using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Serilog;
using ShikshaMitra.EntityFrameworkCore;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.Extensions;

public sealed class ApplicationServiceDiscovery : DefaultConventionalRegistrar
{
	private readonly Dictionary<Assembly, Task<Type[]?>> _candidates = [];

	public ApplicationServiceDiscovery()
	{
		// Scan on one dedicated worker in module order. The registrar synchronously
		// consumes these results, so the scan must not depend on a ThreadPool slot.
		var work = Assemblies.Select(assembly => (Assembly: assembly,
			Result: new TaskCompletionSource<Type[]?>(TaskCreationOptions.RunContinuationsAsynchronously)))
			.ToArray();
		foreach (var item in work)
			_candidates.Add(item.Assembly, item.Result.Task);

		Completion = StartupPreparation.Run(() =>
		{
			try
			{
				foreach (var item in work)
					item.Result.SetResult(Scan(item.Assembly));
			}
			finally
			{
				// Allow ABP to fall back even if preparation stops unexpectedly.
				foreach (var item in work)
					item.Result.TrySetResult(null);
			}
		});
	}

	internal Task Completion { get; }

	internal static Assembly[] Assemblies =>
	[
		typeof(ShikshaMitraApplicationContractsModule).Assembly,
		typeof(ShikshaMitraDomainModule).Assembly,
		typeof(ShikshaMitraApplicationModule).Assembly,
		typeof(ShikshaMitraEntityFrameworkCoreModule).Assembly
	];

	internal void Install(IServiceCollection services)
	{
		var registrars = services.GetConventionalRegistrars();
		var index = registrars.FindIndex(registrar => registrar.GetType() == typeof(DefaultConventionalRegistrar));
		if (index >= 0) registrars[index] = this;
	}

	public override void AddAssembly(IServiceCollection services, Assembly assembly)
	{
		if (!_candidates.Remove(assembly, out var scan) || scan.GetAwaiter().GetResult() is not { } candidates)
		{
			base.AddAssembly(services, assembly);
			return;
		}

		// ABP still handles exclusions, service exposure callbacks, lifetime, keys,
		// replacement and registration in the original assembly order.
		base.AddTypes(services, candidates);
	}

	private Type[]? Scan(Assembly assembly)
	{
		try
		{
			return assembly.GetTypes().Where(type =>
				type.IsClass && !type.IsAbstract && !type.IsGenericType &&
				(GetServiceLifetimeFromClassHierarchy(type).HasValue || type.IsDefined(typeof(DependencyAttribute), true)))
				.ToArray();
		}
		catch (Exception exception)
		{
			// Retry through ABP, including its normal partial type-load diagnostics.
			Log.Warning("Default service discovery will retry {Assembly} ({ExceptionType}).",
				assembly.GetName().Name, exception.GetType().Name);
			return null;
		}
	}
}
