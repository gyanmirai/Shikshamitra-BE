using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using NSubstitute;
using ShikshaMitra.HttpApi.Controllers.Student.Enrollment.Admissions;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using Shouldly;
using Volo.Abp;
using Xunit;

namespace ShikshaMitra.HttpApi.Tests.Students.Enrollment;

public sealed class PublicInquiryTurnstile_Tests
{
	[Theory]
	[InlineData(true, "school.example.test", "public_inquiry", true)]
	[InlineData(false, "school.example.test", "public_inquiry", false)]
	[InlineData(true, "other.example.test", "public_inquiry", false)]
	[InlineData(true, "school.example.test", "different_action", false)]
	public async Task Verifies_provider_success_hostname_and_action(bool success, string hostname, string action, bool accepted)
	{
		var verifier = CreateVerifier(new ProviderHandler(HttpStatusCode.OK, new { success, hostname, action }));
		var context = new DefaultHttpContext();
		context.Request.Headers[PublicInquiryTurnstile.TokenHeader] = "synthetic-token";
		if (accepted) await verifier.VerifyAsync(context);
		else (await Should.ThrowAsync<BusinessException>(() => verifier.VerifyAsync(context))).Code.ShouldBe(PublicInquiryCaptchaErrorCodes.Invalid);
	}

	[Fact]
	public async Task Provider_failure_returns_a_retryable_unavailable_error()
	{
		var verifier = CreateVerifier(new ProviderHandler(HttpStatusCode.ServiceUnavailable, new { }));
		var context = new DefaultHttpContext();
		context.Request.Headers[PublicInquiryTurnstile.TokenHeader] = "synthetic-token";
		(await Should.ThrowAsync<BusinessException>(() => verifier.VerifyAsync(context))).Code.ShouldBe(PublicInquiryCaptchaErrorCodes.Unavailable);
	}

	[Fact]
	public async Task Missing_challenge_requires_verification_and_only_the_site_key_is_returned()
	{
		var verifier = CreateVerifier(new ProviderHandler(HttpStatusCode.OK, new { }));
		var context = new DefaultHttpContext();
		verifier.GetSiteKey(context).ShouldBe("configured-site-key");
		(await Should.ThrowAsync<BusinessException>(() => verifier.VerifyAsync(context))).Code.ShouldBe(PublicInquiryCaptchaErrorCodes.Required);
	}

	[Fact]
	public async Task Missing_production_configuration_prevents_submission()
	{
		var verifier = CreateVerifier(new ProviderHandler(HttpStatusCode.OK, new { }), new Dictionary<string, string?>());
		var context = new DefaultHttpContext();
		verifier.GetSiteKey(context).ShouldBeNull();
		(await Should.ThrowAsync<BusinessException>(() => verifier.VerifyAsync(context))).Code.ShouldBe(PublicInquiryCaptchaErrorCodes.Unavailable);
	}

	[Fact]
	public void Local_test_configuration_is_limited_to_development_on_loopback()
	{
		var config = new Dictionary<string, string?> { ["PublicInquiryTurnstile:UseTestKeys"] = "true" };
		var context = new DefaultHttpContext();
		context.Request.Host = new HostString("localhost");
		context.Connection.RemoteIpAddress = IPAddress.Loopback;
		var handler = new ProviderHandler(HttpStatusCode.OK, new { });
		CreateVerifier(handler, config, Environments.Production).GetSiteKey(context).ShouldBeNull();
		var development = CreateVerifier(handler, config, Environments.Development);
		development.GetSiteKey(context).ShouldBe("1x00000000000000000000AA");
		context.Request.Host = new HostString("school.example.test");
		development.GetSiteKey(context).ShouldBeNull();
	}

	private static PublicInquiryTurnstile CreateVerifier(HttpMessageHandler handler, Dictionary<string, string?>? settings = null, string environmentName = "Production")
	{
		var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings ?? new()
		{
			["PublicInquiryTurnstile:SiteKey"] = "configured-site-key",
			["PublicInquiryTurnstile:SecretKey"] = "configured-secret",
			["PublicInquiryTurnstile:AllowedHostnames:0"] = "school.example.test"
		}).Build();
		var environment = Substitute.For<IHostEnvironment>();
		environment.EnvironmentName.Returns(environmentName);
		var factory = Substitute.For<IHttpClientFactory>();
		factory.CreateClient(PublicInquiryTurnstile.ClientName).Returns(_ => new HttpClient(handler, disposeHandler: false));
		return new PublicInquiryTurnstile(configuration, environment, factory);
	}

	private sealed class ProviderHandler(HttpStatusCode status, object response) : HttpMessageHandler
	{
		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
			Task.FromResult(new HttpResponseMessage(status) { Content = JsonContent.Create(response) });
	}
}
