using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using ShikshaMitra.Security.UserScope;
using Shouldly;
using Volo.Abp;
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
		var service = CreateService(scopes);

		var reviewers = await WithUnitOfWorkAsync(() => service.GetUsersAsync("reviewer-", "reviewers"));

		reviewers.Select(user => user.Id).ShouldBe(new[] { candidates[4].Id, candidates[12].Id });
		var expectedCandidates = candidates.Take(50).Select(user => user.Id).ToArray();
		await scopes.Received(1).GetUserScopesAsync(
			Arg.Is<IReadOnlyCollection<Guid>>(ids => ids.SequenceEqual(expectedCandidates)), Arg.Any<CancellationToken>());
		await scopes.DidNotReceive().GetUserScopeAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>());
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task Reviewer_must_belong_to_the_configured_role(bool belongsToRole)
	{
		var tenantId = Guid.NewGuid();
		using var tenant = GetRequiredService<ICurrentTenant>().Change(tenantId);
		var role = new IdentityRole(Guid.NewGuid(), "Reviewers", tenantId);
		var reviewer = NewUser("assigned-reviewer", tenantId);
		if (belongsToRole) reviewer.AddRole(role.Id);
		await WithUnitOfWorkAsync(async () =>
		{
			await GetRequiredService<IRepository<IdentityRole, Guid>>().InsertAsync(role, autoSave: true);
			await GetRequiredService<IRepository<IdentityUser, Guid>>().InsertAsync(reviewer);
		});

		var scopes = Substitute.For<IUserScopeService>();
		scopes.GetUserScopeAsync(reviewer.Id, Arg.Any<CancellationToken>())
			.Returns(new UserScopeContext { TenantId = tenantId, UserId = reviewer.Id, IsAdmin = true });
		var cycle = new AdmissionCycle(Guid.NewGuid(), tenantId, "Admissions", "ADM", Guid.NewGuid(),
			new DateTime(2026, 4, 1), new DateTime(2026, 6, 30));
		var offering = new AdmissionOffering(Guid.NewGuid(), tenantId, cycle.Id, null, Guid.NewGuid(), Guid.NewGuid(),
			Guid.NewGuid(), Guid.NewGuid(), "GRADE_1", true, null, null);
		var offerings = Substitute.For<IRepository<AdmissionOffering, Guid>>();
		offerings.GetQueryableAsync().Returns(new[] { offering }.AsQueryable());
		var service = CreateService(scopes, offerings);

		var policy = new AdmissionReviewPolicy { Version = 1, Enabled = true, ReviewerRole = role.Name, AssignedReviewerId = reviewer.Id };
		var stage = new AdmissionWorkflowStageDefinition(Guid.NewGuid(), Guid.NewGuid(), "REVIEW", "Review",
			AdmissionWorkflowStageType.Review, 1, true, false, null, JsonSerializer.Serialize(new { review = policy }));
		var application = new AdmissionApplication(Guid.NewGuid(), tenantId, "APP-1", Guid.NewGuid(), null, cycle.Id,
			offering.Id, stage.WorkflowDefinitionId, Guid.NewGuid());
		var context = new AdmissionReviewContext(application, null!, stage, policy, AdmissionWorkflowInstanceStatus.Active);

		var issues = await WithUnitOfWorkAsync(() => service.ValidatePolicyAsync(stage));
		var canAssign = await WithUnitOfWorkAsync(() => service.CanAssignHierarchyAsync(reviewer.Id, role.Name, cycle,
			new CreateAdmissionOfferingDto
			{
				BoardId = offering.BoardId, MediumId = offering.MediumId,
				StageId = offering.StageId, StandardId = offering.StandardId
			}));
		var assign = () => WithUnitOfWorkAsync(() => service.EnsureAssigneeAsync(reviewer.Id, context));

		canAssign.ShouldBe(belongsToRole);
		if (belongsToRole)
		{
			issues.ShouldBeEmpty();
			await assign.ShouldNotThrowAsync();
		}
		else
		{
			issues.ShouldHaveSingleItem().Code.ShouldBe(AdmissionReviewErrorCodes.InvalidPolicy);
			(await assign.ShouldThrowAsync<BusinessException>()).Code.ShouldBe(AdmissionReviewErrorCodes.ReviewerNotAllowed);
		}
	}

	private AdmissionReviewPeopleService CreateService(params object[] dependencies)
	{
		var service = ActivatorUtilities.CreateInstance<AdmissionReviewPeopleService>(ServiceProvider, dependencies);
		service.LazyServiceProvider = GetRequiredService<IAbpLazyServiceProvider>();
		return service;
	}

	private static IdentityUser NewUser(string userName, Guid tenantId) =>
		new(Guid.NewGuid(), userName, $"{userName}@example.test", tenantId);
}
