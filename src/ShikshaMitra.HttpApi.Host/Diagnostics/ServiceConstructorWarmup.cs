using System;
using System.Linq;
using System.Threading.Tasks;
using Autofac.Core.Activators.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Serilog;
using ShikshaMitra.Extensions;

namespace ShikshaMitra.Diagnostics;

public static class ServiceConstructorWarmup
{
	public static Task StartAsync(IServiceCollection services)
	{
		// Snapshot before Build mutates the service collection. Factories, instances and
		// open generics have no concrete constructor to prepare at this point.
		var types = services.Where(x => !x.IsKeyedService)
			.Select(x => x.ImplementationType)
			.OfType<Type>()
			.Where(type => type.IsClass && !type.IsAbstract && !type.ContainsGenericParameters)
			.Distinct().ToArray();
		return StartupPreparation.Run(() => Prepare(types));
	}

	private static void Prepare(Type[] types)
	{
		try
		{
			// Autofac caches the compiled invoker by constructor. Binding metadata does
			// not invoke a constructor or resolve any dependency.
			foreach (var type in types)
			foreach (var constructor in type.GetConstructors())
				_ = new ConstructorBinder(constructor);
		}
		catch (Exception exception)
		{
			Log.Warning("Constructor warmup stopped ({ExceptionType}).", exception.GetType().Name);
		}
	}
}
