using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.HR.Notifications;
using Shouldly;
using Xunit;

namespace ShikshaMitra.Communication.Notifications;

public sealed class NotificationSourceActivation_Tests : ShikshaMitraApplicationTestBase<ShikshaMitraApplicationTestModule>
{
	[Fact]
	public void Each_registered_route_can_activate_its_concrete_source_in_the_application_scope()
	{
		using var scope = ServiceProvider.CreateScope();
		var services = scope.ServiceProvider;
		var routes = services.GetServices<INotificationSourceAdapter>().ToArray();
		routes.ShouldNotBeEmpty();
		foreach (var route in routes)
		{
			var concrete = route.GetType().GetGenericArguments().Single();
			var source = (INotificationSourceAdapter)services.GetRequiredService(concrete);
			source.EventKeys.ShouldBe(route.EventKeys);
		}
	}
}

public sealed class NotificationSourceRegistration_Tests
{
	[Fact]
	public void Every_source_is_registered_once_and_keys_can_be_read_without_its_dependencies()
	{
		var services = new ServiceCollection();
		services.AddNotificationSources();
		using var provider = services.BuildServiceProvider(validateScopes: true);
		using var scope = provider.CreateScope();
		var routes = scope.ServiceProvider.GetServices<INotificationSourceAdapter>().ToArray();
		var declared = typeof(ShikshaMitraApplicationModule).Assembly.GetTypes()
			.Where(type => !type.IsAbstract && !type.ContainsGenericParameters &&
				typeof(INotificationSourceAdapter).IsAssignableFrom(type)).ToArray();

		routes.Select(route => route.GetType().GetGenericArguments().Single()).ShouldBe(declared, ignoreOrder: true);
		var keys = routes.SelectMany(route => route.EventKeys).ToArray();
		keys.Distinct(StringComparer.Ordinal).Count().ShouldBe(keys.Length);
		routes.Single(route => route.EventKeys.Contains(HrNotificationEventKeys.PayslipIssued))
			.ShouldBeOfType<DeferredNotificationSource<HrPayslipNotificationSource>>();
	}

	[Fact]
	public async Task A_recipient_recheck_resolves_only_the_selected_source_and_uses_its_own_scope()
	{
		var services = new ServiceCollection();
		var instances = new List<Probe>();
		services.AddTransient(_ =>
		{
			var source = new Probe();
			instances.Add(source);
			return source;
		});
		services.AddTransient<INotificationSourceAdapter, DeferredNotificationSource<Probe>>();
		services.AddNotificationSources();
		using var provider = services.BuildServiceProvider(validateScopes: true);
		var context = new NotificationIntentContext(Guid.NewGuid(), Guid.NewGuid(), "Probe", "Test", Guid.NewGuid(),
			"1", DateTimeOffset.UtcNow, []);
		using var cancellation = new CancellationTokenSource();
		for (var i = 0; i < 2; i++)
		{
			using var scope = provider.CreateScope();
			var route = scope.ServiceProvider.GetServices<INotificationSourceAdapter>()
				.Single(x => x.EventKeys.Contains(context.EventKey));
			instances.Count.ShouldBe(i);
			await Should.ThrowAsync<OperationCanceledException>(() => route.LoadAsync(context, new CancellationToken(true)));
			instances.Count.ShouldBe(i);
			await route.LoadAsync(context, cancellation.Token);
			var delivery = context with { CheckedAt = DateTimeOffset.UtcNow, ActorUserId = Guid.NewGuid() };
			await route.LoadAsync(delivery, cancellation.Token);
			instances.Count.ShouldBe(i + 1);
			instances[i].Calls.ShouldBe(new[] { (context, cancellation.Token), (delivery, cancellation.Token) });
		}
	}

	private sealed class Probe : INotificationSourceDefinition
	{
		public static IReadOnlyCollection<string> SupportedEvents { get; } = ["Probe"];
		public IReadOnlyCollection<string> EventKeys => SupportedEvents;
		public List<(NotificationIntentContext Context, CancellationToken Token)> Calls { get; } = [];

		public Task<NotificationSourceSnapshot> LoadAsync(NotificationIntentContext context, CancellationToken cancellationToken)
		{
			Calls.Add((context, cancellationToken));
			return Task.FromResult(new NotificationSourceSnapshot(false, null, context.SourceRevision, null,
				new Dictionary<string, NotificationVariableValueDto>(), []));
		}
	}
}
