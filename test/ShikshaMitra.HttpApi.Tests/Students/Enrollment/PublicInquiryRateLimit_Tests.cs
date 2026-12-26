using System;
using System.Net;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Shouldly;
using Xunit;

namespace ShikshaMitra.HttpApi.Tests.Students.Enrollment;

[Collection(ApiTestCollection.Name)]
public class PublicInquiryRateLimit_Tests(ShikshaMitraApiTestFactory factory)
{
	[Fact]
	public void Visitor_budget_is_independent_of_link_and_unrelated_routes()
	{
		var options = factory.Services.GetRequiredService<IOptions<RateLimiterOptions>>().Value;
		options.RejectionStatusCode.ShouldBe(StatusCodes.Status429TooManyRequests);
		var limiter = options.GlobalLimiter!;
		var endpoint = new Endpoint(_ => Task.CompletedTask,
			new EndpointMetadataCollection(new EnableRateLimitingAttribute("public-admission-inquiry")), "Inquiry submission");
		var first = new DefaultHttpContext();
		first.Connection.RemoteIpAddress = IPAddress.Parse("192.0.2.10");
		first.SetEndpoint(endpoint);
		first.Request.RouteValues["token"] = "link-one";
		for (var i = 0; i < 30; i++)
		{
			using var lease = limiter.AttemptAcquire(first);
			lease.IsAcquired.ShouldBeTrue();
		}
		first.Request.RouteValues["token"] = "link-two";
		using var exhausted = limiter.AttemptAcquire(first);
		exhausted.IsAcquired.ShouldBeFalse();
		var independent = new DefaultHttpContext();
		independent.Connection.RemoteIpAddress = IPAddress.Parse("192.0.2.11");
		independent.SetEndpoint(endpoint);
		using var allowed = limiter.AttemptAcquire(independent);
		allowed.IsAcquired.ShouldBeTrue();
		first.SetEndpoint(null);
		using var unrelated = limiter.AttemptAcquire(first);
		unrelated.IsAcquired.ShouldBeTrue();
	}
}
