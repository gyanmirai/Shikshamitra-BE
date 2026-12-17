using System;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using ShikshaMitra.Security.Permissions;
using Shouldly;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.Security.UserScope;

[Collection(ApiTestCollection.Name)]
[TestModule(TestTraits.Modules.Security)]
public class ManualAcademicScopeApi_Tests(ShikshaMitraApiTestFactory factory) : ShikshaMitraApiTestBase(factory)
{
	private const string ManualScopeUrl = "/api/app/user-scope/manual-academic-scope";

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Manual_academic_permission_save_preserves_existing_derived_scope()
	{
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		var userId = Guid.NewGuid();
		var derivedId = Guid.NewGuid();
		var allYearsId = Guid.NewGuid();
		var inactiveId = Guid.NewGuid();
		using var services = Factory.Services.CreateScope();
		using var tenant = services.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenantId);
		var units = services.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();
		var assignments = services.ServiceProvider.GetRequiredService<IUserScopeAssignmentRepository>();
		var users = services.ServiceProvider.GetRequiredService<IIdentityUserRepository>();
		using (var seed = units.Begin(requiresNew: true, isTransactional: true))
		{
			var account = $"manual-scope-{userId:N}";
			await users.InsertAsync(new IdentityUser(userId, account, $"{account}@example.invalid", tenantId));
			await assignments.InsertAsync(new UserScopeAssignment(derivedId, tenantId, userId: userId,
				academicYearId: Factory.SeededAcademicYearId, description: "Derived from Academic Access."));
			await assignments.InsertAsync(new UserScopeAssignment(allYearsId, tenantId, userId: userId));
			var inactive = new UserScopeAssignment(inactiveId, tenantId, userId: userId,
				academicYearId: Factory.SeededAcademicYearId, educationBoardId: Factory.SeededBoardId);
			inactive.Deactivate();
			await assignments.InsertAsync(inactive);
			await seed.CompleteAsync();
		}

		var url = $"{ManualScopeUrl}?userId={userId}&academicYearId={Factory.SeededAcademicYearId}";
		var before = await GetAndReadAsync<ManualAcademicScopeDto>(url);
		before.Scopes.ShouldBeEmpty();
		using var response = await Client.PutAsJsonAsync(ManualScopeUrl, new
		{
			academicYearId = Factory.SeededAcademicYearId,
			userIds = new[] { userId },
			scopes = new[] { new { educationBoardId = Factory.SeededBoardId } },
			clearExisting = false,
			expectedRevision = before.Revision
		}, JsonOptions);
		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());

		var after = await GetAndReadAsync<ManualAcademicScopeDto>(url);
		after.Scopes.Single().EducationBoardId.ShouldBe(Factory.SeededBoardId);
		after.Revision.ShouldNotBe(before.Revision);
		using var unchanged = await Client.PutAsJsonAsync(ManualScopeUrl, new UpdateManualAcademicScopeDto
		{
			AcademicYearId = Factory.SeededAcademicYearId,
			UserIds = [userId],
			Scopes = after.Scopes,
			ExpectedRevision = after.Revision
		}, JsonOptions);
		unchanged.StatusCode.ShouldBe(HttpStatusCode.OK, await unchanged.Content.ReadAsStringAsync());
		var noChanges = await unchanged.Content.ReadFromJsonAsync<BulkScopeAssignmentResultDto>(JsonOptions);
		noChanges.ShouldNotBeNull();
		noChanges.AssignmentsCreated.ShouldBe(0);
		noChanges.DeletedAssignments.ShouldBe(0);

		using var stale = await Client.PutAsJsonAsync(ManualScopeUrl, new
		{
			academicYearId = Factory.SeededAcademicYearId,
			userIds = new[] { userId },
			scopes = Array.Empty<object>(),
			clearExisting = true,
			expectedRevision = before.Revision
		}, JsonOptions);
		var staleBody = await stale.Content.ReadAsStringAsync();
		stale.StatusCode.ShouldBe(HttpStatusCode.Conflict, staleBody);
		using var problem = JsonDocument.Parse(staleBody);
		problem.RootElement.GetProperty("errorCode").GetString().ShouldBe(UserScopeErrorCodes.ManualAcademicScopeChanged);

		using var read = units.Begin(requiresNew: true);
		var rows = await assignments.GetUserAssignmentsAsync(userId);
		rows.ShouldContain(row => row.Id == derivedId && row.IsActive);
		rows.ShouldContain(row => row.Id == allYearsId && row.IsActive);
		rows.ShouldContain(row => row.EducationBoardId == Factory.SeededBoardId && row.IsActive);
		(await assignments.GetAsync(inactiveId)).IsActive.ShouldBeFalse();
		await read.CompleteAsync();
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Manual_academic_permission_requires_the_exact_editor_permissions()
	{
		var userId = Guid.Parse(TestAuthHandler.TestUserId);
		var readUrl = $"{ManualScopeUrl}?userId={userId}&academicYearId={Factory.SeededAcademicYearId}";
		using var manager = Factory.CreateClient();
		manager.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
			ShikshaMitraPermissions.UserScope.Manage);
		using var deniedRead = await manager.GetAsync(readUrl);
		deniedRead.StatusCode.ShouldBe(HttpStatusCode.Forbidden);

		using var viewer = Factory.CreateClient();
		viewer.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, string.Join(",",
			ShikshaMitraPermissions.UserScope.Manage, ShikshaMitraPermissions.UserScope.View));
		var draft = await viewer.GetFromJsonAsync<ManualAcademicScopeDto>(readUrl, JsonOptions);
		draft.ShouldNotBeNull();
		using var deniedSave = await viewer.PutAsJsonAsync(ManualScopeUrl, new
		{
			academicYearId = Factory.SeededAcademicYearId,
			userIds = new[] { userId },
			scopes = Array.Empty<object>(),
			clearExisting = true,
			expectedRevision = draft.Revision
		}, JsonOptions);
		deniedSave.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
	}
}
