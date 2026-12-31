using System.Reflection;
using System.Runtime.Loader;
using Microsoft.AspNetCore.Mvc.ApplicationModels;
using Microsoft.Extensions.DependencyInjection;

// This runs in a separate process because limiting the worker pool would affect
// unrelated tests if it were done inside the xUnit test host.
if (args.Length != 1)
	throw new ArgumentException("Pass the directory containing the built HTTP API host.");

ThreadPool.GetMaxThreads(out var workers, out _);
if (workers != 1 || Environment.ProcessorCount < 2)
	throw new InvalidOperationException("Run with two reported processors and one ThreadPool worker.");

var runtime = Path.GetFullPath(args[0]);
AssemblyLoadContext.Default.Resolving += (context, name) =>
{
	var dependency = Path.Combine(runtime, name.Name + ".dll");
	return File.Exists(dependency) ? context.LoadFromAssemblyPath(dependency) : null;
};
var host = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(runtime, "ShikshaMitra.HttpApi.Host.dll"));
var discoveryType = host.GetType("ShikshaMitra.Extensions.ApplicationServiceDiscovery", throwOnError: true)!;
var assemblies = (Assembly[])discoveryType.GetProperty("Assemblies", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;

var registration = Task.Run(() =>
{
	var discovery = Activator.CreateInstance(discoveryType)!;
	var services = new ServiceCollection();
	foreach (var assembly in assemblies)
		discoveryType.GetMethod("AddAssembly")!.Invoke(discovery, [services, assembly]);
	if (services.Count == 0)
		throw new InvalidOperationException("Service discovery produced no descriptors.");
});
if (!registration.Wait(TimeSpan.FromSeconds(20)))
	throw new TimeoutException("Service discovery waited for work queued to an occupied ThreadPool.");
Console.WriteLine("PASS: ABP service discovery on the sole ThreadPool worker.");

using var occupied = new ManualResetEventSlim();
using var release = new ManualResetEventSlim();
var blocker = Task.Run(() =>
{
	occupied.Set();
	release.Wait();
});
if (!occupied.Wait(TimeSpan.FromSeconds(5)))
	throw new TimeoutException("Failed to occupy the sole ThreadPool worker.");

try
{
	using var provider = new ConcurrentProvider();
	var controllerType = host.GetType("ShikshaMitra.Extensions.ControllerModelDiscovery", throwOnError: true)!;
	var discovery = (IApplicationModelProvider)Activator.CreateInstance(controllerType, provider)!;
	var context = new ApplicationModelProviderContext(Enumerable.Repeat(typeof(ProbeController).GetTypeInfo(), 40));
	discovery.OnProvidersExecuting(context);
	if (provider.Executions != 2)
		throw new InvalidOperationException("Controller discovery did not process both batches.");
	Console.WriteLine("PASS: MVC controller discovery with the ThreadPool occupied.");
}
finally
{
	release.Set();
	blocker.GetAwaiter().GetResult();
}

sealed class ProbeController;

sealed class ConcurrentProvider : IApplicationModelProvider, IDisposable
{
	private readonly CountdownEvent _started = new(2);
	private int _executions;
	public int Order => 0;
	public int Executions => Volatile.Read(ref _executions);

	public void OnProvidersExecuting(ApplicationModelProviderContext context)
	{
		Interlocked.Increment(ref _executions);
		_started.Signal();
		if (!_started.Wait(TimeSpan.FromSeconds(5)))
			throw new TimeoutException("A controller batch could not start while the ThreadPool was occupied.");
	}

	public void OnProvidersExecuted(ApplicationModelProviderContext context) { }
	public void Dispose() => _started.Dispose();
}
