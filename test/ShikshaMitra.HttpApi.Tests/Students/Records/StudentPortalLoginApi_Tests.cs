using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenIddict.Abstractions;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Data;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Students.Portal;
using ShikshaMitra.Students.StudentRecords;
using ShikshaMitra.TenantSettings.AcademicSetups;
using ShikshaMitra.TenantSettings.AcademicSetups.EducationBoards;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.EducationMediums;
using ShikshaMitra.TenantSettings.Standards;
using Shouldly;
using Volo.Abp.TenantManagement;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.Students.Records;

[Collection(ApiTestCollection.Name)]
[Trait("Module", "Students")]
[Trait("Tier", "Critical")]
public sealed class StudentPortalLoginApi_Tests(ShikshaMitraApiTestFactory factory) : ShikshaMitraApiTestBase(factory)
{
	[Theory]
	[InlineData("credential-emails", ShikshaMitraSubmodulePermissions.Students.StudentOnboarding.View, HttpStatusCode.Forbidden)]
	[InlineData("documents/override", ShikshaMitraSubmodulePermissions.Students.StudentOnboarding.View, HttpStatusCode.NotFound)]
	public async Task Related_permissions_do_not_allow_email_sending_or_document_override(string route, string grantedPermissions, HttpStatusCode expectedStatus)
	{
		using var client = Factory.CreateClient();
		client.DefaultRequestHeaders.Add("__tenant", TestAuthHandler.TestTenantId);
		client.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, grantedPermissions);
		using var response = await client.PostAsJsonAsync($"/api/student/onboarding/{Guid.NewGuid()}/{route}",
			new { accountType = "student", note = "Permission regression", reason = "Permission regression", concurrencyStamp = "test-stamp", overrideAll = true });
		response.StatusCode.ShouldBe(expectedStatus, await response.Content.ReadAsStringAsync());
	}

	[Fact]
	public async Task Unknown_staff_name_skips_the_mobile_lookup_and_cannot_receive_a_token()
	{
		var clientId = $"staff-name-{Guid.NewGuid():N}";
		await InTenantAsync(async services =>
		{
			await services.GetRequiredService<IOpenIddictApplicationManager>().CreateAsync(new OpenIddictApplicationDescriptor
			{
				ClientId = clientId, ClientType = OpenIddictConstants.ClientTypes.Public,
				Permissions = { OpenIddictConstants.Permissions.Endpoints.Token, OpenIddictConstants.Permissions.GrantTypes.Password }
			});
		});

		using var client = CreateAnonymousClient();
		client.BaseAddress = new Uri("https://localhost");
		client.DefaultRequestHeaders.Add("__tenant", TestAuthHandler.TestTenantId);
		using var scope = Factory.Services.CreateScope();
		var db = scope.ServiceProvider.GetRequiredService<AuthenticationDbContext>();
		using var reads = new SelectCommandCapture("AbpUsers", connection: db.Database.GetDbConnection());
		using var response = await client.PostAsync("/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
		{
			["client_id"] = clientId, ["grant_type"] = "password",
			["username"] = $"missing-{Guid.NewGuid():N}", ["password"] = Guid.NewGuid().ToString("N")
		}));

		response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		var body = await response.Content.ReadFromJsonAsync<JsonElement>();
		body.GetProperty("error").GetString().ShouldBe("invalid_grant");
		body.TryGetProperty("access_token", out _).ShouldBeFalse();
		// ABP can retry a missing user during a password grant. Mobile fallback
		// must not add a third identity lookup for a non-numeric username.
		Assert.InRange(reads.Commands.Count, 1, 2);
	}

	[Fact]
	public async Task Temporary_credentials_require_password_proof_then_change_and_exit_denies_refresh()
	{
		var id = Guid.NewGuid(); var userId = Guid.NewGuid(); var studentId = Guid.NewGuid();
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		var username = "portal-token-" + id.ToString("N"); var email = username + "@example.test";
		var clientId = "portal-test-" + id.ToString("N");
		var phone = "9" + RandomNumberGenerator.GetInt32(500_000_000).ToString("D9", CultureInfo.InvariantCulture);
		await InTenantAsync(async services =>
		{
			var applications = services.GetRequiredService<IOpenIddictApplicationManager>();
			await applications.CreateAsync(new OpenIddictApplicationDescriptor
			{
				ClientId = clientId, ClientType = OpenIddictConstants.ClientTypes.Public,
				Permissions = { OpenIddictConstants.Permissions.Endpoints.Token,
					OpenIddictConstants.Permissions.GrantTypes.Password, OpenIddictConstants.Permissions.GrantTypes.RefreshToken,
					OpenIddictConstants.Permissions.Scopes.Profile, OpenIddictConstants.Permissions.Scopes.Email,
					OpenIddictConstants.Permissions.Prefixes.Scope + "ShikshaMitra" }
			});
			var roles = services.GetRequiredService<IdentityRoleManager>();
			if (!await roles.RoleExistsAsync("Student")) (await roles.CreateAsync(new IdentityRole(Guid.NewGuid(), "Student", tenantId))).Succeeded.ShouldBeTrue();
			var users = services.GetRequiredService<IdentityUserManager>();
			var user = new IdentityUser(userId, username, email, tenantId); user.SetPhoneNumber(phone, false);
			(await users.CreateAsync(user, "Initial-Test-Secret-29!")).Succeeded.ShouldBeTrue();
			(await users.AddToRoleAsync(user, "Student")).Succeeded.ShouldBeTrue();
			user.SetShouldChangePasswordOnNextLogin(true); (await users.UpdateAsync(user)).Succeeded.ShouldBeTrue();
			await services.GetRequiredService<IRepository<Student, Guid>>().InsertAsync(new(studentId, tenantId,
				"Token", "", "Student", Factory.SeededAcademicYearId, Factory.SeededBoardId, Factory.SeededMediumId,
				Factory.SeededMediumStageId, Factory.SeededStandardId, Factory.SeededDivisionId, status: StudentLifeCycleStatusEnum.Enrolled), true);
			await services.GetRequiredService<IRepository<StudentPortalAccountLink, Guid>>().InsertAsync(new(Guid.NewGuid(), tenantId,
				studentId, userId, "student", "self", Guid.Parse(TestAuthHandler.TestUserId)), true);
		});
		using var client = CreateAnonymousClient(); client.BaseAddress = new Uri("https://localhost"); client.DefaultRequestHeaders.Add("__tenant", tenantId.ToString());
		foreach (var missingUsername in new[] { "", " " })
		{
			var missing = await TokenAsync(client, clientId, missingUsername, "Initial-Test-Secret-29!");
			missing.Status.ShouldBe(HttpStatusCode.BadRequest);
			missing.Body.TryGetProperty("access_token", out _).ShouldBeFalse();
			missing.Body.TryGetProperty("changePasswordToken", out _).ShouldBeFalse();
		}
		var wrong = await TokenAsync(client, clientId, email, "Wrong-Test-Secret-29!");
		wrong.Status.ShouldBe(HttpStatusCode.BadRequest); wrong.Body.GetProperty("error").GetString().ShouldBe("invalid_grant");
		wrong.Body.TryGetProperty("changePasswordToken", out _).ShouldBeFalse();
		await InTenantAsync(async services =>
		{
			var users = services.GetRequiredService<IdentityUserManager>(); var user = await users.GetByIdAsync(userId);
			(await users.SetLockoutEnabledAsync(user, true)).Succeeded.ShouldBeTrue();
			(await users.SetLockoutEndDateAsync(user, DateTimeOffset.UtcNow.AddMinutes(5))).Succeeded.ShouldBeTrue();
		});
		var locked = await TokenAsync(client, clientId, email, "Initial-Test-Secret-29!");
		locked.Status.ShouldBe(HttpStatusCode.BadRequest); locked.Body.TryGetProperty("changePasswordToken", out _).ShouldBeFalse();
		await InTenantAsync(async services =>
		{
			var users = services.GetRequiredService<IdentityUserManager>();
			(await users.SetLockoutEndDateAsync(await users.GetByIdAsync(userId), null)).Succeeded.ShouldBeTrue();
		});
		var unconfirmed = await TokenAsync(client, clientId, email, "Initial-Test-Secret-29!");
		unconfirmed.Status.ShouldBe(HttpStatusCode.BadRequest);
		unconfirmed.Body.GetProperty("error_description").GetString().ShouldBe("RequiresConfirmUser");
		unconfirmed.Body.TryGetProperty("changePasswordToken", out _).ShouldBeFalse();
		await InTenantAsync(async services =>
		{
			var link = await services.GetRequiredService<IRepository<StudentPortalAccountLink, Guid>>()
				.GetAsync(x => x.UserId == userId && x.StudentId == studentId);
			var deliveries = services.GetRequiredService<IRepository<StudentCredentialEmailRequest, Guid>>();
			var pending = new StudentCredentialEmailRequest(Guid.NewGuid(), tenantId, Guid.NewGuid(), studentId,
				link.Id, userId, "student", email, Guid.Parse(TestAuthHandler.TestUserId), DateTime.UtcNow);
			var differentEmail = new StudentCredentialEmailRequest(Guid.NewGuid(), tenantId, Guid.NewGuid(), studentId,
				link.Id, userId, "student", "other-owner@example.test", Guid.Parse(TestAuthHandler.TestUserId), DateTime.UtcNow);
			differentEmail.Claim(DateTime.UtcNow);
			differentEmail.Sent(DateTime.UtcNow);
			await deliveries.InsertManyAsync([pending, differentEmail], true);
		});
		var pendingConfirmation = await TokenAsync(client, clientId, email, "Initial-Test-Secret-29!");
		pendingConfirmation.Body.GetProperty("error_description").GetString().ShouldBe("RequiresConfirmUser");
		pendingConfirmation.Body.TryGetProperty("changePasswordToken", out _).ShouldBeFalse();
		// The unconfirmed account must have a matching, successfully sent onboarding credential.
		await InTenantAsync(async services =>
		{
			var link = await services.GetRequiredService<IRepository<StudentPortalAccountLink, Guid>>()
				.GetAsync(x => x.UserId == userId && x.StudentId == studentId);
			var user = await services.GetRequiredService<IdentityUserManager>().GetByIdAsync(userId);
			user.LastPasswordChangeTime.ShouldNotBeNull();
			var delivery = new StudentCredentialEmailRequest(Guid.NewGuid(), tenantId, Guid.NewGuid(), studentId,
				link.Id, userId, "student", email, Guid.Parse(TestAuthHandler.TestUserId), user.LastPasswordChangeTime!.Value.UtcDateTime.AddSeconds(-1));
			delivery.Claim(DateTime.UtcNow);
			delivery.Sent(DateTime.UtcNow);
			await services.GetRequiredService<IRepository<StudentCredentialEmailRequest, Guid>>().InsertAsync(delivery, true);
		});
		var wrongAfterDelivery = await TokenAsync(client, clientId, email, "Wrong-Test-Secret-29!");
		wrongAfterDelivery.Body.TryGetProperty("changePasswordToken", out _).ShouldBeFalse();
		var initial = await TokenAsync(client, clientId, email, "Initial-Test-Secret-29!");
		initial.Status.ShouldBe(HttpStatusCode.BadRequest);
		initial.Body.GetProperty("error_description").GetString().ShouldBe("ShouldChangePasswordOnNextLogin");
		initial.Body.TryGetProperty("access_token", out _).ShouldBeFalse();
		await InTenantAsync(async services =>
			(await services.GetRequiredService<IdentityUserManager>().GetByIdAsync(userId)).EmailConfirmed.ShouldBeFalse());
		var changeToken = initial.Body.GetProperty("changePasswordToken").GetString()!;
		var changed = await TokenAsync(client, clientId, email, "Initial-Test-Secret-29!", new()
		{
			["ChangePasswordToken"] = changeToken, ["NewPassword"] = "Owner-New-Test-Secret-29!"
		});
		changed.Status.ShouldBe(HttpStatusCode.OK); changed.Body.GetProperty("access_token").GetString().ShouldNotBeNullOrWhiteSpace();
		await InTenantAsync(async services =>
		{
			var user = await services.GetRequiredService<IdentityUserManager>().GetByIdAsync(userId);
			user.EmailConfirmed.ShouldBeTrue(); user.ShouldChangePasswordOnNextLogin.ShouldBeFalse();
		});
		(await TokenAsync(client, clientId, phone, "Owner-New-Test-Secret-29!")).Status.ShouldBe(HttpStatusCode.OK);
		// An exact numeric username takes precedence over another account's mobile alias.
		var numericPassword = $"Numeric!7{Guid.NewGuid():N}";
		await InTenantAsync(async services =>
		{
			var users = services.GetRequiredService<IdentityUserManager>();
			var numeric = new IdentityUser(Guid.NewGuid(), phone, $"numeric-{id:N}@example.test", tenantId);
			numeric.SetEmailConfirmed(true);
			(await users.CreateAsync(numeric, numericPassword)).Succeeded.ShouldBeTrue();
			(await users.AddToRoleAsync(numeric, "Teacher")).Succeeded.ShouldBeTrue();
		});
		(await TokenAsync(client, clientId, phone, "Owner-New-Test-Secret-29!")).Status.ShouldBe(HttpStatusCode.BadRequest);
		(await TokenAsync(client, clientId, phone, numericPassword)).Status.ShouldBe(HttpStatusCode.OK);
		await InTenantAsync(async services =>
		{
			var repo = services.GetRequiredService<IRepository<Student, Guid>>();
			var student = await (await repo.GetQueryableAsync()).IgnoreAutoIncludes().AsSplitQuery().SingleAsync(value => value.Id == studentId);
			student.ChangeOperationalStatus(StudentStatus.Left, "Exit access regression"); await repo.UpdateAsync(student, true);
			await services.GetRequiredService<IRepository<StudentPortalAccountLink, Guid>>().DeleteAsync(x => x.StudentId == studentId);
		});
		(await TokenAsync(client, clientId, username, "Owner-New-Test-Secret-29!")).Status.ShouldBe(HttpStatusCode.BadRequest);
		using var refreshResponse = await client.PostAsync("/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
		{
			["client_id"] = clientId, ["grant_type"] = "refresh_token", ["refresh_token"] = changed.Body.GetProperty("refresh_token").GetString()!
		}));
		refreshResponse.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		var staffUsername = "staff-" + id.ToString("N");
		var staffPhone = "9" + RandomNumberGenerator.GetInt32(500_000_000, 1_000_000_000).ToString(CultureInfo.InvariantCulture);
		await InTenantAsync(async services =>
		{
			var users = services.GetRequiredService<IdentityUserManager>();
			var staff = new IdentityUser(Guid.NewGuid(), staffUsername, staffUsername + "@example.test", tenantId);
			staff.SetEmailConfirmed(true); staff.SetPhoneNumber(staffPhone, false);
			(await users.CreateAsync(staff, "Staff-Test-Secret-29!")).Succeeded.ShouldBeTrue();
			(await users.AddToRoleAsync(staff, "Teacher")).Succeeded.ShouldBeTrue();
		});
		// Staff remain on ABP's normal username/email path without child-link checks.
		(await TokenAsync(client, clientId, staffUsername, "Staff-Test-Secret-29!")).Status.ShouldBe(HttpStatusCode.OK);
		(await TokenAsync(client, clientId, staffPhone, "Staff-Test-Secret-29!")).Status.ShouldBe(HttpStatusCode.BadRequest);
	}

	private async Task InTenantAsync(Func<IServiceProvider, Task> action, Guid? schoolId = null)
	{
		using var scope = Factory.Services.CreateScope();
		using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(schoolId ?? Guid.Parse(TestAuthHandler.TestTenantId));
		using var work = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: true);
		await action(scope.ServiceProvider); await work.CompleteAsync();
	}

	private async Task<Guid> CreateOtherSchoolChildAsync()
	{
		var schoolId = Guid.Empty;
		await InTenantAsync(async services =>
		{
			var school = await services.GetRequiredService<TenantManager>().CreateAsync($"Portal-{Guid.NewGuid():N}");
			await services.GetRequiredService<ITenantRepository>().InsertAsync(school, true);
			schoolId = school.Id;
		});

		var childId = Guid.NewGuid();
		await InTenantAsync(async services =>
		{
			var year = await services.GetRequiredService<AcademicYearManager>()
				.CreateAsync($"Portal-{Guid.NewGuid():N}", new DateTime(2018, 6, 1), new DateTime(2019, 5, 31));
			await services.GetRequiredService<IRepository<AcademicYear, Guid>>().InsertAsync(year, true);
			var board = await services.GetRequiredService<EducationBoardManager>().CreateAsync(year.Id, EducationBoardType.CBSE);
			await services.GetRequiredService<IRepository<EducationBoard, Guid>>().InsertAsync(board, true);
			var medium = await services.GetRequiredService<EducationMediumManager>().CreateAsync(board.Id, "Portal English");
			await services.GetRequiredService<IRepository<EducationMedium, Guid>>().InsertAsync(medium, true);
			var stage = await services.GetRequiredService<EducationMediumStageManager>().CreateAsync(medium.Id, "Portal stage");
			await services.GetRequiredService<IRepository<EducationMediumStage, Guid>>().InsertAsync(stage, true);
			var standard = await services.GetRequiredService<StandardManager>().CreateAsync(stage.Id, "Portal class", 6, null);
			await services.GetRequiredService<IRepository<Standard, Guid>>().InsertAsync(standard, true);
			var division = await services.GetRequiredService<DivisionManager>().CreateAsync(standard.Id, "Portal A", 30);
			await services.GetRequiredService<IRepository<Division, Guid>>().InsertAsync(division, true);
			await services.GetRequiredService<IRepository<Student, Guid>>().InsertAsync(
				new(childId, schoolId, "Outside", "", "School", year.Id, board.Id, medium.Id, stage.Id,
					standard.Id, division.Id, status: StudentLifeCycleStatusEnum.Enrolled), true);
		}, schoolId);
		return childId;
	}

	[Fact]
	public async Task Parent_can_open_siblings_until_last_child_is_off_and_restoring_requires_a_new_session()
	{
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		var userId = Guid.NewGuid();
		var email = $"app-access-{userId:N}@example.test";
		var clientId = $"app-access-{userId:N}";
		var first = Guid.NewGuid();
		var second = Guid.NewGuid();
		var unrelated = Guid.NewGuid();
		var otherSchoolChild = await CreateOtherSchoolChildAsync();
		var selfUserId = Guid.NewGuid();
		var selfEmail = $"student-access-{selfUserId:N}@example.test";
		const string password = "Portal-Test-Secret-29!";
		await InTenantAsync(async services =>
		{
			var applications = services.GetRequiredService<IOpenIddictApplicationManager>();
			await applications.CreateAsync(new OpenIddictApplicationDescriptor
			{
				ClientId = clientId, ClientType = OpenIddictConstants.ClientTypes.Public,
				Permissions = { OpenIddictConstants.Permissions.Endpoints.Token,
					OpenIddictConstants.Permissions.GrantTypes.Password, OpenIddictConstants.Permissions.GrantTypes.RefreshToken,
					OpenIddictConstants.Permissions.Scopes.Profile, OpenIddictConstants.Permissions.Scopes.Email,
					OpenIddictConstants.Permissions.Prefixes.Scope + "ShikshaMitra" }
			});
			var roles = services.GetRequiredService<IdentityRoleManager>();
			var users = services.GetRequiredService<IdentityUserManager>();
			foreach (var (id, address, role) in new[] { (userId, email, "Parent"), (selfUserId, selfEmail, "Student") })
			{
				if (!await roles.RoleExistsAsync(role))
					(await roles.CreateAsync(new IdentityRole(Guid.NewGuid(), role, tenantId))).Succeeded.ShouldBeTrue();
				var user = new IdentityUser(id, address, address, tenantId);
				user.SetEmailConfirmed(true);
				(await users.CreateAsync(user, password)).Succeeded.ShouldBeTrue();
				(await users.AddToRoleAsync(user, role)).Succeeded.ShouldBeTrue();
			}
			var students = services.GetRequiredService<IRepository<Student, Guid>>();
			var links = services.GetRequiredService<IRepository<StudentPortalAccountLink, Guid>>();
			foreach (var id in new[] { first, second, unrelated })
			{
				await students.InsertAsync(new(id, tenantId, "App Access", "", "Child", Factory.SeededAcademicYearId,
					Factory.SeededBoardId, Factory.SeededMediumId, Factory.SeededMediumStageId,
					Factory.SeededStandardId, Factory.SeededDivisionId, status: StudentLifeCycleStatusEnum.Enrolled), true);
				if (id == unrelated) continue;
				await links.InsertAsync(new(Guid.NewGuid(), tenantId, id, userId, "guardian", "father", Guid.Parse(TestAuthHandler.TestUserId)), true);
			}
			await links.InsertAsync(new(Guid.NewGuid(), tenantId, first, selfUserId, "student", "self", Guid.Parse(TestAuthHandler.TestUserId)), true);
		});

		using var login = CreateAnonymousClient();
		login.BaseAddress = new Uri("https://localhost");
		login.DefaultRequestHeaders.Add("__tenant", tenantId.ToString());
		using var portal = Factory.CreateClient();
		portal.BaseAddress = login.BaseAddress;
		portal.DefaultRequestHeaders.Add("__tenant", tenantId.ToString());
		portal.DefaultRequestHeaders.Add("X-Test-Real-Bearer", "true");

		const string rosterRoute = "/api/student/onboarding/portal/my-students";
		var original = await TokenAsync(login, clientId, email, password);
		original.Status.ShouldBe(HttpStatusCode.OK);
		SetBearer(original.Body);
		(await RosterAsync()).ShouldBe(new[] { first, second }, ignoreOrder: true);

		using var allowed = await portal.GetAsync($"/api/mobile/v1/students/{first}/profile");
		allowed.StatusCode.ShouldBe(HttpStatusCode.OK);
		foreach (var excluded in new[] { unrelated, otherSchoolChild })
		{
			using var denied = await portal.GetAsync($"/api/mobile/v1/students/{excluded}/profile");
			denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		}

		await SetAppAccessAsync(first, userId, userId, enabled: false);
		(await RosterAsync()).ShouldBe(new[] { second });
		using var deniedChild = await portal.GetAsync($"/api/mobile/v1/students/{first}/profile");
		deniedChild.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		var partialRefresh = await RefreshAsync(original.Body);
		partialRefresh.Status.ShouldBe(HttpStatusCode.OK);
		SetBearer(partialRefresh.Body);
		(await RosterAsync()).ShouldBe(new[] { second });
		var child = await TokenAsync(login, clientId, selfEmail, password);
		child.Status.ShouldBe(HttpStatusCode.OK);
		SetBearer(child.Body);
		(await RosterAsync()).ShouldBe(new[] { first });

		await SetAppAccessAsync(first, null, selfUserId, enabled: false);
		using var deniedStudent = await portal.GetAsync(rosterRoute);
		deniedStudent.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
		(await TokenAsync(login, clientId, selfEmail, password)).Status.ShouldBe(HttpStatusCode.BadRequest);

		await SetAppAccessAsync(second, userId, userId, enabled: false);
		SetBearer(partialRefresh.Body);
		using var deniedSession = await portal.GetAsync(rosterRoute);
		deniedSession.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
		deniedSession.Headers.GetValues("X-ShikshaMitra-Portal-Session").Single().ShouldBe("restricted");
		(await TokenAsync(login, clientId, email, password)).Status.ShouldBe(HttpStatusCode.BadRequest);

		await SetAppAccessAsync(second, userId, userId, enabled: true);
		using var staleSession = await portal.GetAsync(rosterRoute);
		staleSession.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
		(await RefreshAsync(partialRefresh.Body)).Status.ShouldBe(HttpStatusCode.BadRequest);
		var restored = await TokenAsync(login, clientId, email, password);
		restored.Status.ShouldBe(HttpStatusCode.OK);
		SetBearer(restored.Body);
		(await RosterAsync()).ShouldBe(new[] { second });
		var renewed = await RefreshAsync(restored.Body);
		renewed.Status.ShouldBe(HttpStatusCode.OK);
		SetBearer(renewed.Body);
		(await RosterAsync()).ShouldBe(new[] { second });

		void SetBearer(JsonElement tokenResponse) =>
			portal.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokenResponse.GetProperty("access_token").GetString());

		async Task<Guid[]> RosterAsync()
		{
			using var result = await portal.GetAsync(rosterRoute);
			var body = await result.Content.ReadAsStringAsync();
			result.StatusCode.ShouldBe(HttpStatusCode.OK, body);
			using var document = JsonDocument.Parse(body);
			return document.RootElement.GetProperty("data").EnumerateArray().Select(row => row.GetProperty("studentId").GetGuid()).ToArray();
		}

		async Task<(HttpStatusCode Status, JsonElement Body)> RefreshAsync(JsonElement issued)
		{
			using var response = await login.PostAsync("/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
			{
				["grant_type"] = "refresh_token", ["client_id"] = clientId, ["refresh_token"] = issued.GetProperty("refresh_token").GetString()!
			}));
			using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
			return (response.StatusCode, document.RootElement.Clone());
		}

		Task SetAppAccessAsync(Guid studentId, Guid? recipientId, Guid affectedUserId, bool enabled) => InTenantAsync(async services =>
		{
			var restrictions = services.GetRequiredService<IRepository<StudentAppAccessRestriction, Guid>>();
			var row = await restrictions.FindAsync(x => x.TenantId == tenantId && x.StudentId == studentId && x.UserId == recipientId);
			if (row == null)
				await restrictions.InsertAsync(new(Guid.NewGuid(), tenantId, studentId, recipientId, isOff: !enabled), true);
			else
			{
				row.SetEnabled(enabled);
				await restrictions.UpdateAsync(row, true);
			}
			if (!enabled) await services.GetRequiredService<StudentAppAccessEnforcement>()
				.InvalidateFullyBlockedSessionsAsync(new[] { affectedUserId });
		});
	}

	private static async Task<(HttpStatusCode Status, JsonElement Body)> TokenAsync(HttpClient client, string clientId, string username, string password, Dictionary<string, string>? extra = null)
	{
		var form = extra ?? new(); form["client_id"] = clientId; form["grant_type"] = "password";
		form["username"] = username; form["password"] = password; form["scope"] = "openid profile email offline_access ShikshaMitra";
		using var response = await client.PostAsync("/connect/token", new FormUrlEncodedContent(form));
		var content = await response.Content.ReadAsStringAsync();
		content.TrimStart().StartsWith("{").ShouldBeTrue($"Expected token JSON; status {(int)response.StatusCode}: {content}");
		using var document = JsonDocument.Parse(content);
		return (response.StatusCode, document.RootElement.Clone());
	}
}
