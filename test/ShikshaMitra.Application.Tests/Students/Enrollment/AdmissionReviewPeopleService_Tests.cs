using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using ShikshaMitra.Security.UserScope;
using Shouldly;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Xunit;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public class AdmissionReviewPeopleService_Tests
	: ShikshaMitraApplicationTestBase<ShikshaMitraApplicationTestModule>
{
	[Fact]
	public async Task Reviewer_search_resolves_scope_once_for_the_first_fifty_matching_active_users()
	{
		var tenantId = Guid.NewGuid();
		using var tenant = GetRequiredService<ICurrentTenant>().Change(tenantId);
		var candidates = Enumerable.Range(0, 51)
			.Select(index => NewUser($"reviewer-{index:D2}", tenantId)).ToArray();
		var role = new IdentityRole(Guid.NewGuid(), "Reviewers", tenantId);
		var inactive = NewUser("reviewer-00-inactive", tenantId);
		inactive.SetIsActive(false);
		inactive.AddRole(role.Id);
		var users = GetRequiredService<IRepository<IdentityUser, Guid>>();
		var roles = GetRequiredService<IRepository<IdentityRole, Guid>>();
		await WithUnitOfWorkAsync(async () =>
		{
			await roles.InsertAsync(role, autoSave: true);
			foreach (var candidate in candidates.Reverse())
			{
				candidate.AddRole(role.Id);
				await users.InsertAsync(candidate);
			}
			await users.InsertAsync(inactive);
			await users.InsertAsync(NewUser("reviewer-00-wrong-role", tenantId));
			var nonMatching = NewUser("other", tenantId);
			nonMatching.AddRole(role.Id);
			await users.InsertAsync(nonMatching);
		});

		var hasAccess = new[] { candidates[4].Id, candidates[12].Id, candidates[50].Id }.ToHashSet();
		var scopesById = candidates.ToDictionary(user => user.Id, user => new UserScopeContext
		{
			TenantId = tenantId,
			UserId = user.Id,
			IsAdmin = hasAccess.Contains(user.Id)
		});
		var scopes = Substitute.For<IUserScopeService>();
		scopes.GetUserScopesAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<CancellationToken>())
			.Returns(Task.FromResult<IReadOnlyDictionary<Guid, UserScopeContext>>(scopesById));
		scopes.GetUserScopeAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
			.Returns(call => Task.FromResult(scopesById[call.Arg<Guid>()]));
		var service = ActivatorUtilities.CreateInstance<AdmissionReviewPeopleService>(ServiceProvider, scopes);
		service.LazyServiceProvider = GetRequiredService<IAbpLazyServiceProvider>();

		var reviewers = await WithUnitOfWorkAsync(() => service.GetUsersAsync("reviewer-", "reviewers"));

		reviewers.Select(user => user.Id).ShouldBe(new[] { candidates[4].Id, candidates[12].Id });
		var expectedCandidates = candidates.Take(50).Select(user => user.Id).ToArray();
		await scopes.Received(1).GetUserScopesAsync(
			Arg.Is<IReadOnlyCollection<Guid>>(ids => ids.SequenceEqual(expectedCandidates)), Arg.Any<CancellationToken>());
		await scopes.DidNotReceive().GetUserScopeAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>());
	}

	private static IdentityUser NewUser(string userName, Guid tenantId) =>
		new(Guid.NewGuid(), userName, $"{userName}@example.test", tenantId);
}
