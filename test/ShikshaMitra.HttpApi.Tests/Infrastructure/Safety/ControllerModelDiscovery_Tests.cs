using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.ActionConstraints;
using Microsoft.AspNetCore.Mvc.ApplicationModels;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.Extensions.DependencyInjection;
using Volo.Abp;
using Xunit;

namespace ShikshaMitra.Infrastructure.Safety;

[Collection(ApiTestCollection.Name)]
public class ControllerModelDiscovery_Tests(ShikshaMitraApiTestFactory factory)
{
	[Fact]
	public void Discovery_matches_framework_routes_filters_binding_and_authorization_in_order()
	{
		var services = factory.Services;
		var descriptor = services.GetRequiredService<IAbpApplication>().Services.Single(x =>
			x.ServiceType == typeof(IApplicationModelProvider) && !x.IsKeyedService &&
			x.ImplementationType?.FullName == "Microsoft.AspNetCore.Mvc.ApplicationModels.DefaultApplicationModelProvider");
		var original = (IApplicationModelProvider) ActivatorUtilities.CreateInstance(services, descriptor.ImplementationType!);
		var installed = services.GetServices<IApplicationModelProvider>().Single(x => x.Order == original.Order);
		if (Environment.ProcessorCount == 1)
			Assert.Equal(original.GetType(), installed.GetType());
		else
			Assert.Equal(typeof(Program).Assembly, installed.GetType().Assembly);

		var feature = new ControllerFeature();
		services.GetRequiredService<ApplicationPartManager>().PopulateFeature(feature);
		Assert.True(feature.Controllers.Count > 20);
		Compare(feature.Controllers);
		Compare(feature.Controllers.Take(1));
		Compare([]);

		void Compare(IEnumerable<TypeInfo> types)
		{
			var expected = new ApplicationModelProviderContext(types);
			var actual = new ApplicationModelProviderContext(types);
			original.OnProvidersExecuting(expected);
			installed.OnProvidersExecuting(actual);
			original.OnProvidersExecuted(expected);
			installed.OnProvidersExecuted(actual);
			Assert.Equal(expected.Result.Filters.ToArray(), actual.Result.Filters.ToArray());
			Assert.Equal(Describe(expected.Result).ToArray(), Describe(actual.Result).ToArray());
		}
	}

	private static IEnumerable<string> Describe(ApplicationModel application)
	{
		foreach (var controller in application.Controllers)
		{
			Assert.Same(application, controller.Application);
			yield return $"{controller.ControllerType} {controller.ControllerName}";
			foreach (var filter in controller.Filters) yield return filter.GetType().FullName!;
			foreach (var selector in controller.Selectors) yield return Describe(selector);
			foreach (var property in controller.ControllerProperties) yield return property.PropertyName;
			foreach (var action in controller.Actions)
			{
				Assert.Same(controller, action.Controller);
				yield return $"{action.ActionMethod} {action.ActionName}";
				foreach (var filter in action.Filters) yield return filter.GetType().FullName!;
				foreach (var selector in action.Selectors) yield return Describe(selector);
				foreach (var parameter in action.Parameters)
				{
					Assert.Same(action, parameter.Action);
					yield return $"{parameter.ParameterName} {parameter.BindingInfo?.BindingSource?.Id} {parameter.BindingInfo?.BinderModelName}";
				}
			}
		}
	}

	private static string Describe(SelectorModel selector)
	{
		var route = selector.AttributeRouteModel;
		var metadata = selector.EndpointMetadata.Select(item => item is IAuthorizeData access
			? $"{item.GetType()} {access.Policy} {access.Roles} {access.AuthenticationSchemes}"
			: item.GetType().FullName);
		var methods = selector.ActionConstraints.OfType<HttpMethodActionConstraint>().SelectMany(x => x.HttpMethods);
		return $"{route?.Template} {route?.Order} {route?.Name} {string.Join(",", methods)} {string.Join("|", metadata)}";
	}
}