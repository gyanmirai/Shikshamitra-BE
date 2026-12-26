using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using Autofac.Builder;
using Autofac.Extras.DynamicProxy;
using Castle.DynamicProxy;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Academic.HomeworkAssignment;
using ShikshaMitra.Application.Communication;
using ShikshaMitra.Application.HR.Calendar.Holidays;
using ShikshaMitra.HR.Reports;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Identity;
using Xunit;

namespace ShikshaMitra.Infrastructure.Safety;

[Collection(ApiTestCollection.Name)]
public class ApplicationServiceProxy_Tests(ShikshaMitraApiTestFactory factory)
{
	[Theory]
	[InlineData(typeof(IdentityUserManager))]
	[InlineData(typeof(OrganizationUnitManager))]
	public void Identity_managers_reuse_only_the_proxy_type_and_keep_their_interceptors(Type manager)
	{
		var prepared = RegistrationBuilder.ForType(manager).EnableClassInterceptors();
		using var first = factory.Services.CreateScope();
		using var second = factory.Services.CreateScope();
		var service = first.ServiceProvider.GetRequiredService(manager);
		var other = second.ServiceProvider.GetRequiredService(manager);

		service.GetType().ShouldBe(prepared.ActivatorData.ImplementationType);
		other.GetType().ShouldBe(service.GetType());
		other.ShouldNotBeSameAs(service);
		Assert.NotEmpty(Assert.IsAssignableFrom<IProxyTargetAccessor>(service).GetInterceptors());
	}

	[Fact]
	public void Host_reuses_the_prepared_proxy_type_but_creates_independent_service_instances()
	{
		var prepared = RegistrationBuilder.ForType(typeof(CommunicationAppService)).EnableClassInterceptors();
		using var first = factory.Services.CreateScope();
		using var second = factory.Services.CreateScope();
		var service = first.ServiceProvider.GetRequiredService<CommunicationAppService>();
		var other = second.ServiceProvider.GetRequiredService<CommunicationAppService>();

		service.GetType().ShouldBe(prepared.ActivatorData.ImplementationType);
		other.GetType().ShouldBe(service.GetType());
		other.ShouldNotBeSameAs(service);
		other.LazyServiceProvider.ShouldNotBeSameAs(service.LazyServiceProvider);
		Assert.NotEmpty(Assert.IsAssignableFrom<IProxyTargetAccessor>(service).GetInterceptors());
	}

	[Fact]
	public void Non_virtual_service_keeps_interface_interceptors_and_property_injection()
	{
		using var scope = factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		var contract = services.GetRequiredService<IHrTableExportAppService>();
		var proxy = Assert.IsAssignableFrom<IProxyTargetAccessor>(contract);
		var interceptors = proxy.GetInterceptors().SelectMany(x => x.GetType().GetGenericArguments())
			.Select(t => t.Name).ToArray();
		foreach (var name in new[] { "AuthorizationInterceptor", "AuditingInterceptor", "UnitOfWorkInterceptor", "ValidationInterceptor" })
			interceptors.ShouldContain(name);

		var concrete = services.GetRequiredService<HrTableExportAppService>();
		concrete.GetType().ShouldBe(typeof(HrTableExportAppService));
		concrete.LazyServiceProvider.ShouldNotBeNull();
		services.GetRequiredService<CommunicationAppService>().ShouldBeAssignableTo<IProxyTargetAccessor>();
	}

	[Fact]
	public void Services_using_virtual_hooks_must_keep_their_class_proxies()
	{
		var registrations = factory.Services.GetRequiredService<IObjectAccessor<ServiceRegistrationActionList>>().Value!;
		registrations.IsClassInterceptorsDisabled.ShouldBeFalse();
		var selector = registrations.DisabledClassInterceptorsSelectors.Single(x => x.Name == "NonVirtualApplicationServices");
		selector.Predicate(typeof(AssignmentFeedbackAppService)).ShouldBeFalse();
		selector.Predicate(typeof(HolidayAppService)).ShouldBeFalse();
		selector.Predicate(typeof(CommunicationAppService)).ShouldBeFalse();

		const BindingFlags declared = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
		typeof(ApplicationService).GetMethods(declared).Where(m => m.IsVirtual && !m.IsFinal)
			.Select(m => m.Name).Order().ShouldBe(new[] { "CheckPolicyAsync", "CreateLocalizer" });

		// Check compiled calls, including async state machines and partial classes.
		// L invokes CreateLocalizer internally. The other hooks can be called directly.
		var assembly = typeof(ShikshaMitraApplicationModule).Assembly;
		using var stream = File.OpenRead(assembly.Location);
		using var image = new PEReader(stream);
		var metadata = image.GetMetadataReader();
		var hooks = metadata.MemberReferences
			.Where(h => metadata.GetString(metadata.GetMemberReference(h).Name) is "get_L" or "CheckPolicyAsync" or "CreateLocalizer")
			.Select(h => MetadataTokens.GetToken(h)).ToHashSet();
		hooks.ShouldNotBeEmpty();
		var hookCallers = 0;
		foreach (var type in assembly.GetTypes())
		{
			var owner = type;
			while (owner.DeclaringType != null) owner = owner.DeclaringType;
			var disabled = selector.Predicate(owner);
			if (disabled)
			{
				owner.BaseType.ShouldBe(typeof(ApplicationService));
				owner.GetMethods(declared).ShouldNotContain(m => m.IsVirtual && !m.IsFinal);
			}
			foreach (var method in type.GetMethods(declared | BindingFlags.Static).Cast<MethodBase>()
				.Concat(type.GetConstructors(declared)))
			{
				var il = method.GetMethodBody()?.GetILAsByteArray();
				if (il == null || !MethodTokens(il).Any(hooks.Contains)) continue;
				hookCallers++;
				if (disabled)
					Assert.Fail($"Keep the class proxy for {owner.FullName}. Check {type.Name}.{method.Name}.");
			}
		}
		hookCallers.ShouldBeGreaterThan(0, "The scan must still recognize real hook calls.");
	}

	private static readonly Dictionary<short, OpCode> OpCodesByValue = typeof(OpCodes).GetFields()
		.Select(f => (OpCode)f.GetValue(null)!).ToDictionary(o => o.Value);

	// Read whole instructions. Token bytes can also appear by chance across two neighboring instructions.
	private static IEnumerable<int> MethodTokens(byte[] il)
	{
		for (var i = 0; i < il.Length;)
		{
			var code = OpCodesByValue[il[i] == 0xFE ? (short)(0xFE00 | il[i + 1]) : il[i]];
			i += code.Size;
			if (code.OperandType is OperandType.InlineMethod or OperandType.InlineTok) yield return BitConverter.ToInt32(il, i);
			i += code.OperandType switch
			{
				OperandType.InlineNone => 0,
				OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
				OperandType.InlineVar => 2,
				OperandType.InlineI8 or OperandType.InlineR => 8,
				OperandType.InlineSwitch => 4 + 4 * BitConverter.ToInt32(il, i),
				_ => 4
			};
		}
	}
}
