using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NSubstitute;
using ShikshaMitra.HR.Employees.Onboarding;
using ShikshaMitra.Infrastructure.Traits;
using Shouldly;
using Volo.Abp.Emailing;
using Xunit;

namespace ShikshaMitra.HR.Employees;

[Collection(ApiTestCollection.Name)]
[TestModule(TestTraits.Modules.HR)]
public class EmployeeInvitationDeliveryApi_Tests
{
	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Failed_invite_can_be_regenerated_without_logging_the_recipient_or_provider_payload()
	{
		using var factory = new DeliveryFactory();
		await new Scenario(factory).RunAsync();
	}

	private sealed class DeliveryFactory : EmployeeApplicationInvitationApiTestFactory
	{
		public ILogger<EmployeeOnboardingInvitationEmailService> Log { get; } =
			Substitute.For<ILogger<EmployeeOnboardingInvitationEmailService>>();

		protected override void ConfigureWebHost(IWebHostBuilder builder)
		{
			base.ConfigureWebHost(builder);
			builder.ConfigureTestServices(services =>
			{
				var sender = Substitute.For<IEmailSender>();
				sender.SendAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), true, Arg.Any<AdditionalEmailSendingArgs>())
					.Returns(Task.FromException(new InvalidOperationException("Synthetic private invitation")), Task.CompletedTask);
				services.AddSingleton(Log);
				services.AddSingleton(sender);
				services.AddTransient<IEmployeeOnboardingInvitationEmailService, EmployeeOnboardingInvitationEmailService>();
			});
		}
	}

	private sealed class Scenario(DeliveryFactory factory) : ShikshaMitraApiTestBase(factory)
	{
		public async Task RunAsync()
		{
			const string url = "/api/employee-applications";
			var input = new CreateEmployeeApplicationInviteDto
			{
				FirstName = "Delivery", MiddleName = "Api", LastName = "Test",
				Email = $"delivery.{Guid.NewGuid():N}@example.test", MobileNo = "9876543210",
				PositionAppliedFor = "Teacher", DepartmentAppliedFor = "Academics"
			};
			var original = await PostAndReadAsync<EmployeeApplicationInviteDto>(url, input);
			original.EmailDeliverySucceeded.ShouldBeFalse();
			original.EmailDeliveryMessage.ShouldBe("Invite was created, but email could not be sent.");
			var retry = await PostAndReadAsync<EmployeeApplicationInviteDto>($"{url}/{original.Application.Id}/regenerate-link", new { });
			retry.EmailDeliverySucceeded.ShouldBeTrue();
			retry.Application.Id.ShouldBe(original.Application.Id);
			retry.Token.ShouldNotBe(original.Token);

			var warning = factory.Log.ReceivedCalls().Where(call => call.GetMethodInfo().Name == "Log")
				.Select(call => call.GetArguments()).Single(args => Equals(args[0], LogLevel.Warning));
			(warning[3] is null).ShouldBeTrue();
			var message = warning[2]!.ToString()!;
			message.ShouldContain(original.Application.Id.ToString());
			message.ShouldContain(nameof(InvalidOperationException));
			message.ShouldNotContain(input.Email);
			message.ShouldNotContain(original.Token);
		}
	}
}
