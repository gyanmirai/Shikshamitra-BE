using System;
using System.Linq;
using System.Threading.Tasks;
using Autofac;
using Microsoft.AspNetCore.Mvc.ApplicationModels;

namespace ShikshaMitra.Extensions;

internal sealed class ControllerModelDiscovery(IApplicationModelProvider provider) : IApplicationModelProvider
{
	public int Order => provider.Order;

	public static void Register(ContainerBuilder builder)
	{
		// Only MVC's default provider builds independent controller graphs. Leave all
		// other providers, decorators and ABP conventions in their original order.
		var assembly = typeof(ApplicationModel).Assembly;
		if (assembly.GetName().Version?.Major != 10) return;
		var frameworkProvider = assembly.GetType("Microsoft.AspNetCore.Mvc.ApplicationModels.DefaultApplicationModelProvider");
		if (frameworkProvider != null)
			builder.RegisterDecorator<ControllerModelDiscovery, IApplicationModelProvider>(
				context => context.CurrentInstance.GetType() == frameworkProvider);
	}

	public void OnProvidersExecuting(ApplicationModelProviderContext context)
	{
		var batches = context.ControllerTypes.Chunk(20)
			.Select(types => new ApplicationModelProviderContext(types)).ToArray();
		if (batches.Length < 2)
		{
			provider.OnProvidersExecuting(context);
			return;
		}

		var options = new ParallelOptions { MaxDegreeOfParallelism = Math.Min(4, Environment.ProcessorCount) };
		Parallel.ForEach(batches, options, provider.OnProvidersExecuting);

		// MVC copies the global filter list into every result. Publish it once and
		// attach each controller to the original application in discovery order.
		foreach (var filter in batches[0].Result.Filters)
			context.Result.Filters.Add(filter);
		foreach (var batch in batches)
			foreach (var controller in batch.Result.Controllers)
			{
				controller.Application = context.Result;
				context.Result.Controllers.Add(controller);
			}
	}

	public void OnProvidersExecuted(ApplicationModelProviderContext context) => provider.OnProvidersExecuted(context);
}