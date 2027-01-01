using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using OpenIddict.Abstractions;
using OtpNet;
using ShikshaMitra.Security.Authenticator;
using ShikshaMitra.HR.Employees.Status;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using ShikshaMitra.Security.UserScope;
using Shouldly;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.HR.Employees;

public partial class EmployeeStatusApi_Tests
{
	[Fact, TestTier(TestTraits.Tiers.Critical)]
	public async Task Authenticator_enrollment_binds_the_verified_device_to_the_current_account()
	{
		const string path = "/api/security/me/authenticator/";
		var employeeId = await CreateActiveEmployeeAsync("StaffSetup");
		var userId = (await DetailsAsync(employeeId)).UserId!.Value;
		var password = $"Owner!9{Guid.NewGuid():N}";
		var (clientId, username, _) = await PrepareSignInAsync(userId, password);
		using var owner = CreateClientAs(userId);
		using var anonymous = CreateAnonymousClient();
		anonymous.BaseAddress = new Uri("https://localhost");
		using var denied = await anonymous.PostAsJsonAsync(path + "begin", new { password });
		denied.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
		using var wrong = await owner.PostAsJsonAsync(path + "begin", new { password = "incorrect" });
		wrong.EnsureSuccessStatusCode();
		(await wrong.Content.ReadFromJsonAsync<AuthenticatorSetupDto>())!.SetupKey.ShouldBeNull();

		var oldSetup = await BeginAsync();
		var setup = await BeginAsync();
		var code = new Totp(Base32Encoding.ToBytes(setup.SetupKey!)).ComputeTotp();
		var stale = await ConfirmAsync(oldSetup.Ticket!, code);
		stale.RecoveryCodes.Length.ShouldBe(0);
		var result = await ConfirmAsync(setup.Ticket!, code);
		result.RecoveryCodes.Distinct().Count().ShouldBe(10);
		(await ConfirmAsync(setup.Ticket!, code)).RecoveryCodes.Length.ShouldBe(0);
		var repeat = await BeginAsync();
		repeat.AlreadyEnabled.ShouldBeTrue();
		repeat.SetupKey.ShouldBeNull();
		repeat.Ticket.ShouldBeNull();

		anonymous.DefaultRequestHeaders.Add("__tenant", TestAuthHandler.TestTenantId);
		using var login = await anonymous.PostAsync("/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
		{
			["grant_type"] = "password", ["client_id"] = clientId, ["username"] = username, ["password"] = password,
			["scope"] = "openid profile email offline_access ShikshaMitra", ["TwoFactorProvider"] = "Authenticator",
			["TwoFactorCode"] = new Totp(Base32Encoding.ToBytes(setup.SetupKey!)).ComputeTotp()
		}));
		login.StatusCode.ShouldBe(HttpStatusCode.OK);

		async Task<AuthenticatorSetupDto> BeginAsync()
		{
			using var response = await owner.PostAsJsonAsync(path + "begin", new { password });
			response.EnsureSuccessStatusCode();
			response.Headers.CacheControl!.NoStore.ShouldBeTrue();
			return (await response.Content.ReadFromJsonAsync<AuthenticatorSetupDto>())!;
		}

		async Task<AuthenticatorConfirmationDto> ConfirmAsync(string ticket, string code)
		{
			using var response = await owner.PostAsJsonAsync(path + "confirm", new { ticket, code });
			response.EnsureSuccessStatusCode();
			response.Headers.CacheControl!.NoStore.ShouldBeTrue();
			return (await response.Content.ReadFromJsonAsync<AuthenticatorConfirmationDto>())!;
		}
	}

	[Fact, TestTier(TestTraits.Tiers.Critical)]
	public async Task Enrolled_staff_require_a_second_factor_and_recovery_codes_are_single_use()
	{
		var employeeId = await CreateActiveEmployeeAsync("StaffVerification");
		var userId = (await DetailsAsync(employeeId)).UserId!.Value;
		var password = $"Owner!9{Guid.NewGuid():N}";
		var (clientId, username, _) = await PrepareSignInAsync(userId, password);
		var recovery = await InSchoolAsync(async services =>
		{
			var users = services.GetRequiredService<IdentityUserManager>();
			var user = await users.GetByIdAsync(userId);
			(await users.ResetAuthenticatorKeyAsync(user)).Succeeded.ShouldBeTrue();
			(await users.SetTwoFactorEnabledAsync(user, true)).Succeeded.ShouldBeTrue();
			return (await users.GenerateNewTwoFactorRecoveryCodesAsync(user, 1))!.Single();
		});
		using var login = CreateAnonymousClient();
		login.BaseAddress = new Uri("https://localhost");
		login.DefaultRequestHeaders.Add("__tenant", TestAuthHandler.TestTenantId);
		var grant = new Dictionary<string, string>
		{
			["grant_type"] = "password", ["client_id"] = clientId, ["username"] = username, ["password"] = password,
			["scope"] = "openid profile email offline_access ShikshaMitra"
		};

		var challenge = await SubmitAsync(HttpStatusCode.BadRequest);
		challenge.GetProperty("error_description").GetString().ShouldBe("RequiresTwoFactor");
		grant["TwoFactorProvider"] = "Authenticator";
		grant["TwoFactorCode"] = "invalid";
		var rejected = await SubmitAsync(HttpStatusCode.BadRequest);
		rejected.GetProperty("error_description").GetString().ShouldBe("Invalid authenticator code!");
		grant.Remove("TwoFactorProvider");
		grant.Remove("TwoFactorCode");
		grant["RecoveryCode"] = recovery;
		await SubmitAsync(HttpStatusCode.OK);
		var reused = await SubmitAsync(HttpStatusCode.BadRequest);
		reused.GetProperty("error_description").GetString().ShouldBe("Invalid recovery code!");

		async Task<JsonElement> SubmitAsync(HttpStatusCode expected)
		{
			using var response = await login.PostAsync("/connect/token", new FormUrlEncodedContent(grant));
			response.StatusCode.ShouldBe(expected);
			var body = await response.Content.ReadFromJsonAsync<JsonElement>();
			body.TryGetProperty("access_token", out _).ShouldBe(expected == HttpStatusCode.OK);
			return body;
		}
	}

	[Fact, TestTier(TestTraits.Tiers.Critical)]
	public async Task Inactive_staff_cannot_sign_in_until_they_are_active_again()
	{
		var employeeId = await CreateActiveEmployeeAsync("PausedSignIn");
		var userId = (await DetailsAsync(employeeId)).UserId!.Value;
		var password = $"Owner!9{Guid.NewGuid():N}";
		var (clientId, username, scopeId) = await PrepareSignInAsync(userId, password);
		using var login = CreateAnonymousClient();
		login.BaseAddress = new Uri("https://localhost");
		login.DefaultRequestHeaders.Add("__tenant", TestAuthHandler.TestTenantId);

		var first = await SignInAsync();
		first.Status.ShouldBe(HttpStatusCode.OK, first.Body.ToString());
		using var staff = CreateClientAs(userId);
		using (var before = await staff.GetAsync($"{BaseUrl}/assignable-roles"))
			before.StatusCode.ShouldNotBe(HttpStatusCode.Unauthorized);

		(await ChangeAsync(employeeId, 1, TestEffectiveDate)).ShouldBe(HttpStatusCode.OK);

		(await SignInAsync()).Status.ShouldBe(HttpStatusCode.BadRequest);
		(await RefreshAsync(first.Body)).ShouldBe(HttpStatusCode.BadRequest);
		using (var stale = await staff.GetAsync($"{BaseUrl}/assignable-roles"))
			stale.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

		// Saving again, or correcting the date, keeps the login paused and still reversible.
		(await ChangeAsync(employeeId, 1, TestEffectiveDate)).ShouldBe(HttpStatusCode.OK);
		(await ChangeAsync(employeeId, 1, EmployeeTestHelper.SchoolToday)).ShouldBe(HttpStatusCode.OK);
		(await IsActiveAsync(userId)).ShouldBeFalse();

		(await ChangeAsync(employeeId, 0)).ShouldBe(HttpStatusCode.OK);

		(await RefreshAsync(first.Body)).ShouldBe(HttpStatusCode.BadRequest);
		var again = await SignInAsync();
		again.Status.ShouldBe(HttpStatusCode.OK, again.Body.ToString());
		(await InSchoolAsync(async services =>
			(await services.GetRequiredService<IUserScopeAssignmentRepository>().GetAsync(scopeId)).IsActive)).ShouldBeTrue();

		async Task<(HttpStatusCode Status, JsonElement Body)> SignInAsync()
		{
			using var response = await login.PostAsync("/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
			{
				["grant_type"] = "password", ["client_id"] = clientId, ["username"] = username, ["password"] = password,
				["scope"] = "openid profile email offline_access ShikshaMitra"
			}));
			return (response.StatusCode, await response.Content.ReadFromJsonAsync<JsonElement>());
		}

		async Task<HttpStatusCode> RefreshAsync(JsonElement issued)
		{
			using var response = await login.PostAsync("/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
			{
				["grant_type"] = "refresh_token", ["client_id"] = clientId,
				["refresh_token"] = issued.GetProperty("refresh_token").GetString()!
			}));
			return response.StatusCode;
		}
	}

	[Theory, InlineData(false), InlineData(true), TestTier(TestTraits.Tiers.Critical)]
	public async Task Activation_does_not_open_a_login_that_was_closed_for_another_reason(bool markedInactive)
	{
		var employeeId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "ClosedSignIn");
		await SaveSalaryAsync(employeeId);
		var userId = (await DetailsAsync(employeeId)).UserId!.Value;
		await InSchoolAsync(async services =>
		{
			var users = services.GetRequiredService<IdentityUserManager>();
			var user = await users.GetByIdAsync(userId);
			user.SetIsActive(false);
			(await users.UpdateAsync(user)).Succeeded.ShouldBeTrue();
			return true;
		});

		if (markedInactive) (await ChangeAsync(employeeId, 1, EmployeeTestHelper.SchoolToday)).ShouldBe(HttpStatusCode.OK);
		(await ChangeAsync(employeeId, 0)).ShouldBe(HttpStatusCode.OK);

		(await IsActiveAsync(userId)).ShouldBeFalse();
	}

	[Fact, TestTier(TestTraits.Tiers.Critical)]
	public async Task Staff_cannot_mark_themselves_inactive()
	{
		var employeeId = await CreateActiveEmployeeAsync("OwnSignIn");
		var userId = (await DetailsAsync(employeeId)).UserId!.Value;
		using var self = CreateClientAs(userId);

		(await ChangeAsync(employeeId, 1, EmployeeTestHelper.SchoolToday, self)).ShouldBe(HttpStatusCode.Forbidden);

		(await DetailsAsync(employeeId)).Status.ShouldBe(0);
		(await IsActiveAsync(userId)).ShouldBeTrue();
	}

	[Fact, TestTier(TestTraits.Tiers.Critical)]
	public async Task New_staff_can_sign_in_before_activation_until_marked_inactive()
	{
		var employeeId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "NewSignIn");
		var details = await DetailsAsync(employeeId);
		details.Status.ShouldBe(1);
		(await IsActiveAsync(details.UserId!.Value)).ShouldBeTrue();

		(await ChangeAsync(employeeId, 1, EmployeeTestHelper.SchoolToday)).ShouldBe(HttpStatusCode.OK);

		(await IsActiveAsync(details.UserId.Value)).ShouldBeFalse();
	}

	[Fact, TestTier(TestTraits.Tiers.Critical)]
	public async Task Undone_exit_of_inactive_staff_keeps_the_login_off_until_it_is_restored()
	{
		using var first = CreateClientAs(await Factory.SeedVerifiedLeaveAdminAsync());
		using var second = CreateClientAs(await Factory.SeedVerifiedLeaveAdminAsync());
		var employeeId = await CreateActiveEmployeeAsync("UndoneExit");
		var userId = (await DetailsAsync(employeeId)).UserId!.Value;
		var corrections = $"{BaseUrl}/{employeeId}/exit-corrections";
		(await ChangeAsync(employeeId, 1, EmployeeTestHelper.SchoolToday, first)).ShouldBe(HttpStatusCode.OK);
		(await ChangeAsync(employeeId, 2, EmployeeTestHelper.SchoolToday, first)).ShouldBe(HttpStatusCode.OK);
		using var requested = await first.PostAsJsonAsync(corrections,
			new RequestEmployeeExitCorrectionDto { Type = EmployeeExitCorrectionType.UndoExit, Reason = "Entered by mistake" }, JsonOptions);
		requested.StatusCode.ShouldBe(HttpStatusCode.OK, await requested.Content.ReadAsStringAsync());
		var request = (await requested.Content.ReadFromJsonAsync<EmployeeExitCorrectionDto>(JsonOptions))!;
		using var decided = await second.PostAsJsonAsync($"{corrections}/{request.Id}/decision",
			new DecideEmployeeExitCorrectionDto { Approve = true }, JsonOptions);
		decided.StatusCode.ShouldBe(HttpStatusCode.OK, await decided.Content.ReadAsStringAsync());
		(await DetailsAsync(employeeId)).Status.ShouldBe(1);

		(await ChangeAsync(employeeId, 0, client: first)).ShouldBe(HttpStatusCode.OK);
		(await IsActiveAsync(userId)).ShouldBeFalse();

		using var restored = await first.PostAsync($"{corrections}/restore-sign-in", null);
		restored.IsSuccessStatusCode.ShouldBeTrue(await restored.Content.ReadAsStringAsync());
		(await IsActiveAsync(userId)).ShouldBeTrue();
	}

	private async Task<HttpStatusCode> ChangeAsync(Guid employeeId, int status, DateOnly? date = null, HttpClient? client = null)
	{
		using var response = await (client ?? Client).PutAsJsonAsync($"{BaseUrl}/{employeeId}/status",
			new EmployeeStatusUpdateRequest { EmployeeStatusType = status, Remarks = "Sign-in check", EffectiveDate = date }, JsonOptions);
		return response.StatusCode;
	}

	private Task<(string ClientId, string Username, Guid ScopeId)> PrepareSignInAsync(Guid userId, string password) =>
		InSchoolAsync(async services =>
		{
			var clientId = "staff-pause-" + Guid.NewGuid().ToString("N");
			await services.GetRequiredService<IOpenIddictApplicationManager>().CreateAsync(new OpenIddictApplicationDescriptor
			{
				ClientId = clientId, ClientType = OpenIddictConstants.ClientTypes.Public,
				Permissions = { OpenIddictConstants.Permissions.Endpoints.Token,
					OpenIddictConstants.Permissions.GrantTypes.Password, OpenIddictConstants.Permissions.GrantTypes.RefreshToken,
					OpenIddictConstants.Permissions.Scopes.Profile, OpenIddictConstants.Permissions.Scopes.Email,
					OpenIddictConstants.Permissions.Prefixes.Scope + "ShikshaMitra" }
			});
			var users = services.GetRequiredService<IdentityUserManager>();
			var user = await users.GetByIdAsync(userId);
			(await users.RemovePasswordAsync(user)).Succeeded.ShouldBeTrue();
			(await users.AddPasswordAsync(user, password)).Succeeded.ShouldBeTrue();
			user.SetShouldChangePasswordOnNextLogin(false);
			(await users.UpdateAsync(user)).Succeeded.ShouldBeTrue();
			var scope = await services.GetRequiredService<IUserScopeAssignmentRepository>().InsertAsync(
				new UserScopeAssignment(Guid.NewGuid(), user.TenantId, userId: userId, description: "Synthetic staff access"), autoSave: true);
			return (clientId, user.UserName, scope.Id);
		});

	private async Task<T> InSchoolAsync<T>(Func<IServiceProvider, Task<T>> action)
	{
		using var scope = Factory.Services.CreateScope();
		using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
		using var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: true);
		var result = await action(scope.ServiceProvider);
		await unit.CompleteAsync();
		return result;
	}
}
