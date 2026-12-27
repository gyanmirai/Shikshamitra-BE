using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Autofac;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using ShikshaMitra.Application.Contracts.Groups;
using ShikshaMitra.Application.Contracts.HR.Calendar.CalendarView;
using ShikshaMitra.Application.Groups;
using ShikshaMitra.Application.HR.Calendar.CalendarView;
using ShikshaMitra.Security.UserScope;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Users;
using Xunit;

namespace ShikshaMitra.HR.Calendar;

[Collection(ApiTestCollection.Name)]
public class CalendarReadActivation_Tests(ShikshaMitraApiTestFactory factory)
{
	[Theory]
	[InlineData(typeof(ICalendarViewAppService), typeof(CalendarItemDetailsService))]
	[InlineData(typeof(CalendarViewReadService), typeof(IGroupAppService))]
	[InlineData(typeof(CalendarViewVisibilityService), typeof(IGroupAppService))]
	[InlineData(typeof(IGroupAppService), typeof(StudentAudienceRules))]
	[InlineData(typeof(IGroupAppService), typeof(EmployeeAudienceRules))]
	public void Calendar_activation_skips_unused_workflows(Type contract, Type unrelated)
	{
		using var scope = factory.Services.GetRequiredService<ILifetimeScope>().BeginLifetimeScope(builder =>
			builder.Register<object>(_ => throw new InvalidOperationException($"Unexpected dependency: {unrelated}")).As(unrelated));
		Assert.IsAssignableFrom(contract, scope.Resolve(contract));
	}

	[Fact]
	public async Task Only_scoped_readers_resolve_membership_and_each_year_is_checked_separately()
	{
		var id = Guid.NewGuid();
		var firstYear = Guid.NewGuid();
		var secondYear = Guid.NewGuid();
		var group = Guid.NewGuid();
		var actor = Substitute.For<ICurrentUser>();
		var scopes = Substitute.For<IUserScopeService>();
		var groups = Substitute.For<IGroupAppService>();
		var membership = new Lazy<IGroupAppService>(() => groups);
		using var services = new ServiceCollection().AddSingleton(actor).BuildServiceProvider();
		var visibility = new CalendarViewVisibilityService(membership, scopes,
			new Lazy<HrUserScopeAccessService>(() => throw new InvalidOperationException("Unexpected denial")))
		{
			LazyServiceProvider = new AbpLazyServiceProvider(services)
		};

		actor.Id.Returns((Guid?)null);
		Assert.Same(CalendarVisibilityContext.Restricted, await visibility.ResolveAsync(firstYear));
		actor.Id.Returns(id);
		scopes.GetUserScopeAsync(id).Returns(new UserScopeContext { UserId = id, IsAdmin = true });
		Assert.Same(CalendarVisibilityContext.Admin, await visibility.ResolveAsync(firstYear));
		Assert.False(membership.IsValueCreated);

		scopes.GetUserScopeAsync(id).Returns(new UserScopeContext { UserId = id, MediumStageIds = [Guid.NewGuid()] });
		groups.GetUserGroupIdsAsync(id, firstYear).Returns(new List<Guid> { group });
		groups.GetUserGroupIdsAsync(id, secondYear).Returns(new List<Guid>());
		var first = await visibility.ResolveAsync(firstYear);
		Assert.False(first.IsAdmin);
		Assert.Equal(group, Assert.Single(first.UserGroupIds));
		var second = await visibility.ResolveAsync(secondYear);
		Assert.False(second.IsAdmin);
		Assert.Empty(second.UserGroupIds);
		await groups.Received(1).GetUserGroupIdsAsync(id, firstYear);
		await groups.Received(1).GetUserGroupIdsAsync(id, secondYear);
	}
}
