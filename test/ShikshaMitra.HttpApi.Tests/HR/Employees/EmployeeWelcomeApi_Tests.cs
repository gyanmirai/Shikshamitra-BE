using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using OpenIddict.Abstractions;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using Shouldly;
using Volo.Abp.Account.Emailing;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.HR.Employees;

// A separate host captures mail. Keep its lifetime outside the shared API fixture.
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class EmployeeWelcomeCollection : ICollectionFixture<EmployeeWelcomeApi_Tests.WelcomeFactory>
{
	public const string Name = "Staff account setup";
}

[Collection(EmployeeWelcomeCollection.Name)]
[TestModule(TestTraits.Modules.HR)]
public class EmployeeWelcomeApi_Tests(EmployeeWelcomeApi_Tests.WelcomeFactory factory)
{
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Staff_owner_can_set_a_password_only_once_using_welcome_or_recovery(bool useRecovery)
	{
		factory.Welcome.ClearReceivedCalls();
		factory.Reset.ClearReceivedCalls();
		factory.Welcome.SendWelcomeEmailAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<EmployeeAccountSetup>())
			.Returns(useRecovery ? Task.FromException(new InvalidOperationException("Synthetic sender failure")) : Task.CompletedTask);
		await new Scenario(factory).RunAsync(useRecovery);
	}

	public sealed class WelcomeFactory : ShikshaMitraApiTestFactory
	{
		public IEmployeeEmailService Welcome { get; } = Substitute.For<IEmployeeEmailService>();
		public IAccountEmailer Reset { get; } = Substitute.For<IAccountEmailer>();

		protected override void ConfigureWebHost(IWebHostBuilder builder)
		{
			base.ConfigureWebHost(builder);
			builder.ConfigureTestServices(services =>
			{
				services.AddSingleton(Welcome);
				services.AddSingleton(Reset);
			});
		}
	}

	private sealed class Scenario(WelcomeFactory factory) : ShikshaMitraApiTestBase(factory)
	{
		public async Task RunAsync(bool useRecovery)
		{
			var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, "Welcome", factory: Factory);
			var welcome = factory.Welcome.ReceivedCalls().Single().GetArguments();
			welcome[0].ShouldBe(employee.Email);
			var setup = (EmployeeAccountSetup)welcome[2]!;
			setup.UserId.ShouldBe(employee.UserId!.Value);
			setup.TenantId.ShouldBe(Guid.Parse(TestAuthHandler.TestTenantId));
			var username = setup.Username;
			username.ShouldNotBe(employee.Email);
			username.ShouldStartWith("testwelc-");

			if (useRecovery) username = employee.Email!;

			var clientId = "staff-test-" + Guid.NewGuid().ToString("N");
			using (var scope = Factory.Services.CreateScope())
			using (scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId)))
			using (var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true))
			{
				await scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>().CreateAsync(
					new OpenIddictApplicationDescriptor
					{
						ClientId = clientId, ClientType = OpenIddictConstants.ClientTypes.Public,
						Permissions = { OpenIddictConstants.Permissions.Endpoints.Token, OpenIddictConstants.Permissions.GrantTypes.Password,
							OpenIddictConstants.Permissions.Prefixes.Scope + "ShikshaMitra" }
					});
				await unit.CompleteAsync();
			}

			using var owner = CreateAnonymousClient();
			owner.BaseAddress = new Uri("https://localhost");
			owner.DefaultRequestHeaders.Add("__tenant", TestAuthHandler.TestTenantId);
			using var first = await LoginAsync(setup.ResetToken);
			first.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
			var challenge = await first.Content.ReadFromJsonAsync<JsonElement>();
			challenge.TryGetProperty("access_token", out _).ShouldBeFalse();

			const string url = "/api/account/reset-password";
			var resetToken = setup.ResetToken;
			if (useRecovery)
			{
				using var forgot = await owner.PostAsJsonAsync("/api/account/send-password-reset-code",
					new { employee.Email, appName = "shikshamitra-nextjs" });
				forgot.EnsureSuccessStatusCode();
				var resetArgs = factory.Reset.ReceivedCalls().Single().GetArguments();
				((Volo.Abp.Identity.IdentityUser)resetArgs[0]!).Id.ShouldBe(employee.UserId!.Value);
				resetToken = (string)resetArgs[1]!;
				using var stale = await owner.PostAsJsonAsync(url,
					new { employee.UserId, resetToken = setup.ResetToken, password = $"Stale!9{Guid.NewGuid():N}" });
				stale.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
			}
			var input = new { employee.UserId, resetToken, password = $"Owner!9{Guid.NewGuid():N}" };
			using var wrongSchool = CreateAnonymousClient();
			wrongSchool.BaseAddress = owner.BaseAddress;
			using var outside = await wrongSchool.PostAsJsonAsync(url, input);
			outside.StatusCode.ShouldBe(HttpStatusCode.NotFound);
			using var weakPassword = await owner.PostAsJsonAsync(url, new { employee.UserId, resetToken, password = "Password1!" });
			weakPassword.IsSuccessStatusCode.ShouldBeFalse();
			(await weakPassword.Content.ReadAsStringAsync()).ShouldContain("PasswordCommonOrCompromised");
			using var reset = await owner.PostAsJsonAsync(url, input);
			reset.EnsureSuccessStatusCode();
			using var replay = await owner.PostAsJsonAsync(url,
				new { employee.UserId, resetToken, password = $"Stale!9{Guid.NewGuid():N}" });
			replay.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
			using var login = await LoginAsync(input.password);
			login.StatusCode.ShouldBe(HttpStatusCode.OK);
			(await login.Content.ReadFromJsonAsync<JsonElement>()).TryGetProperty("access_token", out var accessToken).ShouldBeTrue();
			owner.DefaultRequestHeaders.Remove("X-Skip-Auth");
			owner.DefaultRequestHeaders.Add("X-Test-Real-Bearer", "true");
			owner.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken.GetString());
			using var weakChange = await owner.PostAsJsonAsync("/api/account/my-profile/change-password",
				new { currentPassword = input.password, newPassword = "Password1!" });
			weakChange.IsSuccessStatusCode.ShouldBeFalse();
			(await weakChange.Content.ReadAsStringAsync()).ShouldContain("PasswordCommonOrCompromised");

			Task<HttpResponseMessage> LoginAsync(string password) => owner.PostAsync("/connect/token",
				new FormUrlEncodedContent(new Dictionary<string, string>
				{
					["grant_type"] = "password", ["client_id"] = clientId,
					["username"] = username, ["password"] = password, ["scope"] = "ShikshaMitra"
				}));
		}
	}
}
