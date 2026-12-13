using System;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using Shouldly;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.Security.UserScope;

[TestModule(TestTraits.Modules.Security)]
public sealed class ManualAcademicScopePostgres_Tests
{
	private const string ConnectionVariable = "SECURITY_MANUAL_SCOPE_POSTGRES";
	private const string Route = "/api/app/user-scope/manual-academic-scope";

	[ManualScopePostgresFact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Overlapping_manual_saves_allow_only_one_writer_from_the_same_revision()
	{
		using var factory = new SecurityPostgresTestFactory(ConnectionVariable);
		using var first = factory.CreateClient();
		using var second = factory.CreateClient();
		var userId = Guid.NewGuid();
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		using (var services = factory.Services.CreateScope())
		using (services.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenantId))
		using (var unit = services.ServiceProvider.GetRequiredService<IUnitOfWorkManager>()
			       .Begin(requiresNew: true, isTransactional: true))
		{
			var account = $"manual-scope-concurrency-{userId:N}";
			await services.ServiceProvider.GetRequiredService<IIdentityUserRepository>()
				.InsertAsync(new IdentityUser(userId, account, $"{account}@example.invalid", tenantId));
			await unit.CompleteAsync();
		}

		var readRoute = $"{Route}?userId={userId}&academicYearId={factory.SeededAcademicYearId}";
		var draft = await first.GetFromJsonAsync<ManualAcademicScopeDto>(readRoute);
		draft.ShouldNotBeNull();
		draft.Scopes.ShouldBeEmpty();

		var board = new BulkScopeAssignmentScopeDto { EducationBoardId = factory.SeededBoardId };
		var boardOnly = new UpdateManualAcademicScopeDto
		{
			UserIds = [userId], AcademicYearId = factory.SeededAcademicYearId,
			ExpectedRevision = draft.Revision, Scopes = [board]
		};
		var yearWide = new UpdateManualAcademicScopeDto
		{
			UserIds = [userId], AcademicYearId = factory.SeededAcademicYearId,
			ExpectedRevision = draft.Revision, Scopes = [new()]
		};
		var results = await Task.WhenAll(first.PutAsJsonAsync(Route, boardOnly), second.PutAsJsonAsync(Route, yearWide));
		using var boardResult = results[0];
		using var yearResult = results[1];
		results.Select(result => result.StatusCode).Order().ShouldBe(
			[HttpStatusCode.OK, HttpStatusCode.Conflict]);

		var saved = await first.GetFromJsonAsync<ManualAcademicScopeDto>(readRoute);
		saved.ShouldNotBeNull();
		saved.Revision.ShouldNotBe(draft.Revision);
		saved.Scopes.Single().EducationBoardId.ShouldBe(boardResult.IsSuccessStatusCode ? board.EducationBoardId : null);
	}

	private sealed class ManualScopePostgresFactAttribute : FactAttribute
	{
		public ManualScopePostgresFactAttribute()
		{
			if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(ConnectionVariable)))
				Skip = "Requires an empty disposable loopback PostgreSQL database.";
		}
	}
}
