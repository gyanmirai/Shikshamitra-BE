using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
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

[Collection(ApiTestCollection.Name)]
[TestModule(TestTraits.Modules.Security)]
public class UserScopeDescriptionApi_Tests(ShikshaMitraApiTestFactory factory) : ShikshaMitraApiTestBase(factory)
{
	private const string ScopeUrl = "/api/app/user-scope";
	private const string CurrentDerivedDescription = "Derived from Academic Access.";
	private const string LegacyDerivedDescription = "Derived from Academic Permissions.";

	[Theory]
	[InlineData(CurrentDerivedDescription)]
	[InlineData(LegacyDerivedDescription)]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Derived_assignment_description_cannot_be_replaced_by_an_ordinary_note(string derivedDescription)
	{
		var userId = await CreateSubjectAsync();
		var derivedId = Guid.NewGuid();
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		using var services = Factory.Services.CreateScope();
		using var tenant = services.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenantId);
		var units = services.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();
		var assignments = services.ServiceProvider.GetRequiredService<IUserScopeAssignmentRepository>();
		using (var seed = units.Begin(requiresNew: true, isTransactional: true))
		{
			var derived = new UserScopeAssignment(derivedId, tenantId, userId: userId,
				academicYearId: Factory.SeededAcademicYearId, description: derivedDescription);
			derived.Deactivate();
			await assignments.InsertAsync(derived);
			await seed.CompleteAsync();
		}

		using var response = await ChangeDescriptionAsync(derivedId, "Reviewed the annual staffing plan");
		using var read = units.Begin(requiresNew: true);
		var saved = await assignments.GetAsync(derivedId);
		saved.Description.ShouldBe(derivedDescription, $"HTTP {(int)response.StatusCode}");
		saved.IsActive.ShouldBeFalse();
		await read.CompleteAsync();
		await RequireBusinessErrorAsync(response, UserScopeErrorCodes.AcademicSourceDescriptionManaged);
	}

	[Theory]
	[InlineData(CurrentDerivedDescription)]
	[InlineData(LegacyDerivedDescription)]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Manual_assignment_creation_and_editing_accept_ordinary_notes_only(string derivedDescription)
	{
		var userId = await CreateSubjectAsync();
		var input = new CreateUserScopeAssignmentDto
		{
			UserId = userId,
			AcademicYearId = Factory.SeededAcademicYearId,
			EducationBoardId = Factory.SeededBoardId,
			Description = "Temporary board coverage"
		};
		var manual = await PostAndReadAsync<UserScopeAssignmentDto>($"{ScopeUrl}/assign-scope", input);
		manual.Description.ShouldBe(input.Description);
		using var edit = await ChangeDescriptionAsync(manual.Id, "Board coverage confirmed");
		edit.IsSuccessStatusCode.ShouldBeTrue(await edit.Content.ReadAsStringAsync());

		input.Description = derivedDescription;
		input.EducationBoardId = null;
		using var create = await Client.PostAsJsonAsync($"{ScopeUrl}/assign-scope", input, JsonOptions);
		await RequireBusinessErrorAsync(create, UserScopeErrorCodes.ReservedAcademicSourceDescription);

		using var bulk = await Client.PostAsJsonAsync($"{ScopeUrl}/bulk-assign", new BulkScopeAssignmentDto
		{
			UserIds = [userId], AcademicYearId = Factory.SeededAcademicYearId,
			Scopes = [new()], Description = derivedDescription
		}, JsonOptions);
		await RequireBusinessErrorAsync(bulk, UserScopeErrorCodes.ReservedAcademicSourceDescription);

		using var rename = await ChangeDescriptionAsync(manual.Id, derivedDescription);
		await RequireBusinessErrorAsync(rename, UserScopeErrorCodes.ReservedAcademicSourceDescription);

		var saved = await ReadAssignmentAsync(userId);
		saved.Id.ShouldBe(manual.Id);
		saved.Description.ShouldBe("Board coverage confirmed");

		var bulkSaved = await PostAndReadAsync<BulkScopeAssignmentResultDto>($"{ScopeUrl}/bulk-assign", new BulkScopeAssignmentDto
		{
			UserIds = [userId], AcademicYearId = Factory.SeededAcademicYearId,
			Scopes = [new() { EducationBoardId = Factory.SeededBoardId }], Description = "Updated board coverage"
		});
		bulkSaved.AssignmentsCreated.ShouldBe(1);
		(await ReadAssignmentAsync(userId)).Description.ShouldBe("Updated board coverage");
	}

	private Task<HttpResponseMessage> ChangeDescriptionAsync(Guid assignmentId, string description) =>
		Client.PutAsync($"{ScopeUrl}/{assignmentId}/description?description={Uri.EscapeDataString(description)}", null);

	private async Task<Guid> CreateSubjectAsync()
	{
		var userId = Guid.NewGuid();
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		using var services = Factory.Services.CreateScope();
		using var tenant = services.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenantId);
		using var units = services.ServiceProvider.GetRequiredService<IUnitOfWorkManager>()
			.Begin(requiresNew: true, isTransactional: true);
		var users = services.ServiceProvider.GetRequiredService<IIdentityUserRepository>();
		var account = $"scope-description-{userId:N}";
		await users.InsertAsync(new IdentityUser(userId, account, $"{account}@example.invalid", tenantId));
		await units.CompleteAsync();
		return userId;
	}

	private async Task<UserScopeAssignment> ReadAssignmentAsync(Guid userId)
	{
		using var services = Factory.Services.CreateScope();
		using var tenant = services.ServiceProvider.GetRequiredService<ICurrentTenant>()
			.Change(Guid.Parse(TestAuthHandler.TestTenantId));
		using var read = services.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		var assignments = services.ServiceProvider.GetRequiredService<IUserScopeAssignmentRepository>();
		var saved = (await assignments.GetUserAssignmentsAsync(userId)).ShouldHaveSingleItem();
		await read.CompleteAsync();
		return saved;
	}

	private static async Task RequireBusinessErrorAsync(HttpResponseMessage response, string expectedCode)
	{
		var body = await response.Content.ReadAsStringAsync();
		response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, body);
		using var problem = JsonDocument.Parse(body);
		problem.RootElement.GetProperty("errorCode").GetString().ShouldBe(expectedCode);
		problem.RootElement.GetProperty("detail").GetString().ShouldNotBeNullOrWhiteSpace();
	}
}
