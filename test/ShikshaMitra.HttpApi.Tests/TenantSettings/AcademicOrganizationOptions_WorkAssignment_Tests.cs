using System;
using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using ShikshaMitra.HR.Employees.Onboarding;
using ShikshaMitra.Infrastructure.Traits;
using Shouldly;
using Xunit;

namespace ShikshaMitra.TenantSettings;

public partial class AcademicOrganizationOptionsApi_Tests
{
	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task WorkAssignment_Invite_Rejects_Foreign_Tenant_Organization_Id()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var local = await SeedAcademicOrganizationsAsync();
		var foreign = await SeedAcademicOrganizationsAsync(Guid.NewGuid());
		var response = await Client.PostAsJsonAsync("/api/employee-applications", new CreateEmployeeApplicationInviteDto
		{
			Email = $"foreign-work-assignment.{Guid.NewGuid():N}@example.com",
			WorkAssignment = new()
			{
				Mode = EmployeeWorkAssignmentModes.SpecificOrganizations, AcademicYearId = local.AcademicYearId,
				OrganizationIds = [foreign.CbseEnglishSecondaryStageId]
			}
		}, JsonOptions);
		response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync());
	}

	internal async Task AssertWorkAssignmentRoundTripAsync()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var seeded = await SeedAcademicOrganizationsAsync();
		var response = await Client.PostAsJsonAsync("/api/employee-applications", new CreateEmployeeApplicationInviteDto
		{
			Email = $"work-assignment.{Guid.NewGuid():N}@example.com", PositionAppliedFor = "Peon",
			WorkAssignment = new()
			{
				Mode = EmployeeWorkAssignmentModes.SpecificOrganizations, AcademicYearId = seeded.AcademicYearId,
				OrganizationIds = [seeded.CbseEnglishSecondaryStageId, seeded.GsebGujaratiPrimaryStageId]
			}
		}, JsonOptions);
		response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
		var invite = (await response.Content.ReadFromJsonAsync<EmployeeApplicationInviteDto>(JsonOptions))!;
		invite.Application.WorkAssignment!.OrganizationLabels.ShouldBe(["CBSE - English - Secondary", "GSEB - Gujarati - Primary"]);
		using var applicant = CreateAnonymousClient();
		applicant.DefaultRequestHeaders.Add("X-Employee-Application-Token", invite.Token);
		var publicResponse = await applicant.GetFromJsonAsync<PublicEmployeeApplicationDto>(
			"/api/public/employee-applications", JsonOptions);
		publicResponse!.WorkAssignment!.OrganizationIds.ShouldBe([seeded.CbseEnglishSecondaryStageId, seeded.GsebGujaratiPrimaryStageId]);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task WorkAssignment_Invite_Rejects_Other_Year_And_Actor_Scope_Ids(bool restrictedActor)
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var seeded = await SeedAcademicOrganizationsAsync();
		var actorId = Guid.NewGuid();
		if (restrictedActor)
			await EnsureUserHasBoardScopeAsync(actorId, seeded.AcademicYearId, seeded.CbseBoardId);
		using var client = restrictedActor ? CreateClientAs(actorId) : Factory.CreateClient();
		var response = await client.PostAsJsonAsync("/api/employee-applications", new CreateEmployeeApplicationInviteDto
		{
			Email = $"invalid-work-assignment.{Guid.NewGuid():N}@example.com",
			WorkAssignment = new()
			{
				Mode = EmployeeWorkAssignmentModes.SpecificOrganizations, AcademicYearId = seeded.AcademicYearId,
				OrganizationIds = [restrictedActor ? seeded.GsebGujaratiPrimaryStageId : seeded.OtherYearStageId]
			}
		}, JsonOptions);
		// Invitations need school-wide access, so a board-scoped actor is refused before the assignment is checked.
		response.StatusCode.ShouldBe(restrictedActor ? HttpStatusCode.Forbidden : HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync());
	}
}
