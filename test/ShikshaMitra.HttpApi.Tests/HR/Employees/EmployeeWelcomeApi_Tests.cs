using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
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

[Collection(ApiTestCollection.Name)]
[TestModule(TestTraits.Modules.HR)]
public class EmployeeWelcomeApi_Tests
{
	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Staff_owner_must_change_the_temporary_password_before_receiving_a_token()
	{
		using var factory = new WelcomeFactory();
		await new Scenario(factory).RunAsync();
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Failed_welcome_still_allows_recovery_of_the_same_account()
	{
		using var factory = new WelcomeFactory();
		factory.Welcome.SendWelcomeEmailAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>())
			.Returns(Task.FromException(new InvalidOperationException("Synthetic provider failure")));
		await new Scenario(factory).RunAsync(failedDelivery: true);
	}

	private sealed class WelcomeFactory : ShikshaMitraApiTestFactory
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
		public async Task RunAsync(bool failedDelivery = false)
		{
			var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, "Welcome", factory: Factory);
			var welcome = factory.Welcome.ReceivedCalls().Single().GetArguments();
			welcome[0].ShouldBe(employee.Email);
			var username = failedDelivery ? employee.Email : (string)welcome[2]!;
			var temporary = failedDelivery ? null : (string)welcome[3]!;
			if (temporary != null)
			{
				username.ShouldNotBe(employee.Email);
				username.ShouldStartWith("testwelc-");
				temporary.Any(char.IsUpper).ShouldBeTrue();
				temporary.Any(char.IsLower).ShouldBeTrue();
				temporary.Any(char.IsDigit).ShouldBeTrue();
				temporary.Any(c => !char.IsLetterOrDigit(c)).ShouldBeTrue();
			}

			var clientId = "staff-test-" + Guid.NewGuid().ToString("N");
			using (var scope = Factory.Services.CreateScope())
			using (scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId)))
			using (var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true))
			{
				await scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>().CreateAsync(
					new OpenIddictApplicationDescriptor
					{
						ClientId = clientId, ClientType = OpenIddictConstants.ClientTypes.Public,
						Permissions = { OpenIddictConstants.Permissions.Endpoints.Token, OpenIddictConstants.Permissions.GrantTypes.Password }
					});
				await unit.CompleteAsync();
			}

			using var owner = CreateAnonymousClient();
			owner.BaseAddress = new Uri("https://localhost");
			owner.DefaultRequestHeaders.Add("__tenant", TestAuthHandler.TestTenantId);
			if (temporary != null)
			{
				using var first = await LoginAsync(temporary);
				first.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
				var challenge = await first.Content.ReadFromJsonAsync<JsonElement>();
				challenge.TryGetProperty("access_token", out _).ShouldBeFalse();
				challenge.GetProperty("error_description").GetString().ShouldBe("PASSWORD_CHANGE_REQUIRED");
			}

			using var forgot = await owner.PostAsJsonAsync("/api/account/send-password-reset-code",
				new { employee.Email, appName = "shikshamitra-nextjs" });
			forgot.EnsureSuccessStatusCode();
			var resetArgs = factory.Reset.ReceivedCalls().Single().GetArguments();
			((Volo.Abp.Identity.IdentityUser)resetArgs[0]!).Id.ShouldBe(employee.UserId!.Value);
			var resetToken = (string)resetArgs[1]!;
			var input = new { employee.UserId, resetToken, password = $"Owner!9{Guid.NewGuid():N}" };
			const string url = "/api/account/reset-password";
			using var reset = await owner.PostAsJsonAsync(url, input);
			reset.EnsureSuccessStatusCode();
			using var replay = await owner.PostAsJsonAsync(url, input);
			replay.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
			if (temporary != null)
			{
				using var expired = await LoginAsync(temporary);
				expired.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
			}
			using var login = await LoginAsync(input.password);
			login.StatusCode.ShouldBe(HttpStatusCode.OK);
			(await login.Content.ReadFromJsonAsync<JsonElement>()).TryGetProperty("access_token", out _).ShouldBeTrue();

			Task<HttpResponseMessage> LoginAsync(string password) => owner.PostAsync("/connect/token",
				new FormUrlEncodedContent(new Dictionary<string, string>
				{
					["grant_type"] = "password", ["client_id"] = clientId,
					["username"] = username, ["password"] = password
				}));
		}
	}
}
