using System;
using System.Reflection;
using System.Runtime.Loader;
using Xunit;

namespace ShikshaMitra.Migrations;

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class OfflineMigrationCollection
{
	public const string Name = "Offline migration model";
}

internal static class OfflineMigrationModel
{
	// Npgsql caches the process switch on first use, including in unrelated translation tests.
	public static void Verify(Type testClass, string verificationMethod)
	{
		const string setting = "Npgsql.EnableLegacyTimestampBehavior";
		AppContext.TryGetSwitch(setting, out var previous);
		var assemblyPath = testClass.Assembly.Location;
		var context = new MigrationLoadContext(assemblyPath);
		try
		{
			AppContext.SetSwitch(setting, false);
			var isolated = context.LoadFromAssemblyPath(assemblyPath).GetType(testClass.FullName!, throwOnError: true)!;
			var verify = isolated.GetMethod(verificationMethod, BindingFlags.NonPublic | BindingFlags.Static)!;
			verify.CreateDelegate<Action>()();
		}
		finally
		{
			AppContext.SetSwitch(setting, previous);
			context.Unload();
		}
	}

	private sealed class MigrationLoadContext(string path) : AssemblyLoadContext(isCollectible: true)
	{
		private readonly AssemblyDependencyResolver _resolver = new(path);

		protected override Assembly? Load(AssemblyName name) =>
			_resolver.ResolveAssemblyToPath(name) is { } file ? LoadFromAssemblyPath(file) : null;
	}
}
