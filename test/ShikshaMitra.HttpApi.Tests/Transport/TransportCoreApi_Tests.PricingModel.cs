using System;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Common.Responses;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.TenantSettings.AcademicSetups;
using ShikshaMitra.TenantSettings.AcademicYears;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.Transport;

public partial class TransportCoreApi_Tests
{
	private const string PricingPath = "/api/transport/pricing-model";

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Pricing_Unlock_Requires_Persisted_Admin_And_Acknowledgement_When_A_Route_Uses_It()
	{
		var yearId = await CreatePricingYearAsync();
		var mediumId = await CreateSharedStopFareMediumAsync(yearId);
		var scope = $"?academicYearId={yearId}";
		var unlockPath = PricingPath + "/unlock" + scope;
		var initial = (await GetAndReadAsync<Result<TransportPricingModelStateDto>>(PricingPath + scope)).Data!;
		var initialInput = new LockTransportPricingModelDto("SchoolFixed", "Monthly", initial.AcademicYearStart, 800m);
		var locked = (await PostAndReadAsync<Result<TransportPricingModelStateDto>>(PricingPath + scope, initialInput)).Data!;
		var unlock = new UnlockTransportPricingModelDto(locked.Current!.Id);

		var adminId = await CreatePricingActorAsync(admin: true);
		var nonAdminId = await CreatePricingActorAsync(admin: false);
		using var admin = CreateClientAs(adminId);
		using var nonAdmin = CreateClientAs(nonAdminId);
		// The test authentication scheme issues an admin claim by default for both users.
		using var nonAdminUnlock = await nonAdmin.PostAsJsonAsync(unlockPath, unlock, JsonOptions);
		nonAdminUnlock.StatusCode.ShouldBe(HttpStatusCode.Forbidden);

		var beforeRoute = (await admin.GetFromJsonAsync<Result<TransportPricingModelStateDto>>(PricingPath + scope, JsonOptions))!.Data!;
		beforeRoute.CanUnlock.ShouldBeTrue();
		beforeRoute.UnlockRequiresWarning.ShouldBeFalse();
		await CreateRouteAsync(mediumId, UniqueName("Affected route"));

		var withRoute = (await admin.GetFromJsonAsync<Result<TransportPricingModelStateDto>>(PricingPath + scope, JsonOptions))!.Data!;
		withRoute.UnlockRequiresWarning.ShouldBeTrue();
		using var requiresAcknowledgement = await admin.PostAsJsonAsync(unlockPath, unlock, JsonOptions);
		requiresAcknowledgement.StatusCode.ShouldBe(HttpStatusCode.Conflict, await requiresAcknowledgement.Content.ReadAsStringAsync());
		(await requiresAcknowledgement.Content.ReadAsStringAsync()).ShouldContain(TransportPricingModelErrorCodes.UnlockAcknowledgementRequired);

		using var unlockedResponse = await admin.PostAsJsonAsync(unlockPath, unlock with { AcknowledgeUsage = true }, JsonOptions);
		unlockedResponse.StatusCode.ShouldBe(HttpStatusCode.OK, await unlockedResponse.Content.ReadAsStringAsync());
		var unlocked = (await unlockedResponse.Content.ReadFromJsonAsync<Result<TransportPricingModelStateDto>>(JsonOptions))!.Data!;
		unlocked.IsLocked.ShouldBeFalse();
		unlocked.EditId.ShouldNotBeNull();
		unlocked.Current.ShouldBe(locked.Current);

		var future = initial.Today.AddDays(1);
		var revision = new LockTransportPricingModelDto("DistanceBased", "Quarterly", future, RatePerKm: 24m, EditId: unlocked.EditId);
		var editorView = (await nonAdmin.GetFromJsonAsync<Result<TransportPricingModelStateDto>>(PricingPath + scope, JsonOptions))!.Data!;
		editorView.CanManage.ShouldBeTrue();
		editorView.CanUnlock.ShouldBeFalse();
		editorView.EditId.ShouldBeNull();
		using var forbiddenRelock = await nonAdmin.PostAsJsonAsync(PricingPath + scope, revision, JsonOptions);
		forbiddenRelock.StatusCode.ShouldBe(HttpStatusCode.Forbidden, await forbiddenRelock.Content.ReadAsStringAsync());
		using var relockedResponse = await admin.PostAsJsonAsync(PricingPath + scope, revision, JsonOptions);
		relockedResponse.StatusCode.ShouldBe(HttpStatusCode.OK, await relockedResponse.Content.ReadAsStringAsync());
		var relocked = (await relockedResponse.Content.ReadFromJsonAsync<Result<TransportPricingModelStateDto>>(JsonOptions))!.Data!;
		relocked.IsLocked.ShouldBeTrue();
		relocked.Current.ShouldBe(locked.Current);
		relocked.Scheduled.Single().Model.ShouldBe("DistanceBased");
		relocked.Scheduled.Single().FeePeriod.ShouldBe("Quarterly");
		relocked.Scheduled.Single().RatePerKm.ShouldBe(24m);
		using var stale = await admin.PostAsJsonAsync(unlockPath, unlock with { AcknowledgeUsage = true }, JsonOptions);
		stale.StatusCode.ShouldBe(HttpStatusCode.Conflict);

		using var services = Factory.Services.CreateScope();
		using var tenant = services.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
		using var unit = services.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		var reader = services.ServiceProvider.GetRequiredService<TransportPricingModelReader>();
		(await reader.ResolveAsync(yearId, initial.Today)).ShouldBe(locked.Current);
		(await reader.ResolveAsync(yearId, future)).ShouldBe(relocked.Scheduled.Single());
	}

	private async Task<Guid> CreatePricingActorAsync(bool admin)
	{
		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
		using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		var id = Guid.NewGuid();
		var users = services.GetRequiredService<IdentityUserManager>();
		var user = new IdentityUser(id, $"pricing-{id:N}", $"pricing-{id:N}@example.test", tenantId);
		(await users.CreateAsync(user)).Succeeded.ShouldBeTrue();
		if (admin)
		{
			var roles = services.GetRequiredService<IdentityRoleManager>();
			if (await roles.FindByNameAsync("admin") is null)
				(await roles.CreateAsync(new IdentityRole(Guid.NewGuid(), "admin", tenantId))).Succeeded.ShouldBeTrue();
			(await users.AddToRoleAsync(user, "admin")).Succeeded.ShouldBeTrue();
		}
		else
		{
			await services.GetRequiredService<IRepository<UserScopeAssignment, Guid>>().InsertAsync(
				new UserScopeAssignment(Guid.NewGuid(), tenantId, userId: id,
					description: "Pricing editor test scope"));
		}
		await unit.CompleteAsync();
		return id;
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Pricing_Unlock_Warns_For_A_Student_Assignment_Even_When_The_Route_Is_A_Draft()
	{
		var yearId = await CreatePricingYearAsync();
		var mediumId = await CreateSharedStopFareMediumAsync(yearId);
		var scope = $"?academicYearId={yearId}";
		var initial = (await GetAndReadAsync<Result<TransportPricingModelStateDto>>(PricingPath + scope)).Data!;
		var input = new LockTransportPricingModelDto("SchoolFixed", "Monthly", initial.AcademicYearStart, 800m);
		var saved = (await PostAndReadAsync<Result<TransportPricingModelStateDto>>(PricingPath + scope, input)).Data!;
		var adminId = await CreatePricingActorAsync(admin: true);
		using var admin = CreateClientAs(adminId);
		using (var services = Factory.Services.CreateScope())
		{
			var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
			using var tenant = services.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenantId);
			using var unit = services.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			var route = TransportRoute.CreatePlanningDraft(Guid.NewGuid(), tenantId, mediumId,
				UniqueName("Draft route"), UniqueName("DRAFT"), null, "Start", "End");
			route.SetAcademicYear(yearId);
			await services.ServiceProvider.GetRequiredService<IRepository<TransportRoute, Guid>>().InsertAsync(route);
			var member = new TransportMember(Guid.NewGuid(), tenantId, mediumId, TransportMemberType.Student,
				Guid.NewGuid(), null, "Synthetic student", null, null, null, null, null, null, null);
			member.SetAcademicYear(yearId);
			await services.ServiceProvider.GetRequiredService<IRepository<TransportMember, Guid>>().InsertAsync(member);
			var assignment = new TransportMemberRouteAssignment(Guid.NewGuid(), tenantId, mediumId, member.Id,
				route.Id, Guid.NewGuid(), null, DateTime.UtcNow, 800m, null);
			assignment.SetAcademicYear(yearId);
			assignment.RecordPricingVersion(saved.Current!.Id, "Monthly", null);
			await services.ServiceProvider.GetRequiredService<IRepository<TransportMemberRouteAssignment, Guid>>().InsertAsync(assignment);
			await unit.CompleteAsync();
		}

		var impacted = (await admin.GetFromJsonAsync<Result<TransportPricingModelStateDto>>(PricingPath + scope, JsonOptions))!.Data!;
		impacted.UnlockRequiresWarning.ShouldBeTrue();

		var unusedYearId = await CreatePricingYearAsync();
		var unusedScope = $"?academicYearId={unusedYearId}";
		var unused = (await PostAndReadAsync<Result<TransportPricingModelStateDto>>(PricingPath + unusedScope, input)).Data!;
		using var response = await admin.PostAsJsonAsync(PricingPath + "/unlock" + unusedScope,
			new UnlockTransportPricingModelDto(unused.Current!.Id), JsonOptions);
		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
		(await response.Content.ReadFromJsonAsync<Result<TransportPricingModelStateDto>>(JsonOptions))!.Data!.IsLocked.ShouldBeFalse();
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Pricing_Model_Should_Lock_By_Academic_Year_And_Keep_Older_Rates()
	{
		var yearId = await CreatePricingYearAsync();
		var scope = $"?academicYearId={yearId}";
		var initial = (await GetAndReadAsync<Result<TransportPricingModelStateDto>>(PricingPath + scope)).Data!;
		initial.CanManage.ShouldBeTrue();
		initial.IsLocked.ShouldBeFalse();

		var firstRate = new LockTransportPricingModelDto("SchoolFixed", "Quarterly", initial.AcademicYearStart, 800m);
		var locked = (await PostAndReadAsync<Result<TransportPricingModelStateDto>>(PricingPath + scope, firstRate)).Data!;
		locked.IsLocked.ShouldBeTrue();
		locked.Current!.Amount.ShouldBe(800m);
		locked.Current.FeePeriod.ShouldBe("Quarterly");

		using var rejectedChange = await Client.PostAsJsonAsync(PricingPath + scope,
			new LockTransportPricingModelDto("StopBased", "Yearly", initial.AcademicYearStart), JsonOptions);
		rejectedChange.StatusCode.ShouldBe(HttpStatusCode.Conflict);
		(await rejectedChange.Content.ReadAsStringAsync()).ShouldContain(TransportPricingModelErrorCodes.AlreadyLocked);

		var tomorrow = initial.Today.AddDays(1);
		var scheduled = (await PostAndReadAsync<Result<TransportPricingModelStateDto>>(PricingPath + "/rates" + scope,
			new ScheduleTransportPricingRateDto(tomorrow, 950m))).Data!;
		scheduled.Current.ShouldBe(locked.Current);
		scheduled.Scheduled.Single().Amount.ShouldBe(950m);
		scheduled.Scheduled.Single().FeePeriod.ShouldBe("Quarterly");
		scheduled.Scheduled.Single().Id.ShouldNotBe(locked.Current.Id);

		var independentYearId = await CreatePricingYearAsync();
		var independentYear = (await GetAndReadAsync<Result<TransportPricingModelStateDto>>(
			$"{PricingPath}?academicYearId={independentYearId}")).Data!;
		independentYear.IsLocked.ShouldBeFalse();

		using var services = Factory.Services.CreateScope();
		var currentTenant = services.ServiceProvider.GetRequiredService<ICurrentTenant>();
		using var tenant = currentTenant.Change(Guid.Parse(TestAuthHandler.TestTenantId));
		using var unit = services.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		var reader = services.ServiceProvider.GetRequiredService<TransportPricingModelReader>();
		(await reader.ResolveAsync(yearId, initial.Today)).ShouldBe(locked.Current);
		(await reader.ResolveAsync(yearId, tomorrow)).ShouldBe(scheduled.Scheduled.Single());
		(await reader.ResolveAsync(yearId, initial.AcademicYearEnd.AddDays(1))).ShouldBeNull();
		(await reader.ResolveAsync(independentYearId, tomorrow)).ShouldBeNull();
		using var otherTenant = currentTenant.Change(Guid.NewGuid());
		(await reader.ResolveAsync(yearId, tomorrow)).ShouldBeNull();
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Pricing_Model_Should_Lock_Future_Selection_And_Require_Write_Permission()
	{
		var yearId = await CreatePricingYearAsync();
		var scope = $"?academicYearId={yearId}";
		var initial = (await GetAndReadAsync<Result<TransportPricingModelStateDto>>(PricingPath + scope)).Data!;
		var input = new LockTransportPricingModelDto("DistanceBased", "Monthly", initial.Today.AddDays(1), RatePerKm: 23.45m);

		using var viewOnly = CreateClientAs(Guid.Parse(TestAuthHandler.TestUserId));
		viewOnly.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
			ShikshaMitraSubmodulePermissions.Transport.Settings_FeeConfiguration.View);
		using var readResponse = await viewOnly.GetAsync(PricingPath + scope);
		readResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
		(await readResponse.Content.ReadFromJsonAsync<Result<TransportPricingModelStateDto>>(JsonOptions))!
			.Data!.CanManage.ShouldBeFalse();
		using var forbidden = await viewOnly.PostAsJsonAsync(PricingPath + scope, input, JsonOptions);
		forbidden.StatusCode.ShouldBe(HttpStatusCode.Forbidden);

		using var invalidDate = await Client.PostAsJsonAsync(PricingPath + scope,
			input with { EffectiveFrom = initial.AcademicYearEnd.AddDays(1) }, JsonOptions);
		invalidDate.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		(await invalidDate.Content.ReadAsStringAsync()).ShouldContain(TransportPricingModelErrorCodes.EffectiveDateOutsideAcademicYear);

		var locked = (await PostAndReadAsync<Result<TransportPricingModelStateDto>>(PricingPath + scope, input)).Data!;
		locked.IsLocked.ShouldBeTrue();
		locked.Current.ShouldBeNull();
		locked.Scheduled.Single().Model.ShouldBe("DistanceBased");
		locked.Scheduled.Single().RatePerKm.ShouldBe(23.45m);

		using var duplicateDate = await Client.PostAsJsonAsync(PricingPath + "/rates" + scope,
			new ScheduleTransportPricingRateDto(input.EffectiveFrom, RatePerKm: 30m), JsonOptions);
		duplicateDate.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		(await duplicateDate.Content.ReadAsStringAsync()).ShouldContain(TransportPricingModelErrorCodes.RevisionDateRequired);
	}

	private async Task<Guid> CreatePricingYearAsync()
	{
		using var services = Factory.Services.CreateScope();
		using var tenant = services.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
		using var unit = services.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		var today = DateTime.UtcNow.Date;
		var year = await services.ServiceProvider.GetRequiredService<AcademicYearManager>()
			.CreateAsync($"Pricing {Guid.NewGuid():N}", today.AddMonths(-1), today.AddMonths(6));
		await services.ServiceProvider.GetRequiredService<IRepository<AcademicYear, Guid>>().InsertAsync(year);
		await unit.CompleteAsync();
		return year.Id;
	}
}
