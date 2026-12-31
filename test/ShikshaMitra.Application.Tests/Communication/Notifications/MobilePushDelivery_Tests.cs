using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using NSubstitute;
using Shouldly;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Entities.Events;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Guids;
using Volo.Abp.Identity;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Timing;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.Communication.Notifications;

public sealed class MobilePushDelivery_Tests : IDisposable
{
	private readonly string _file = Path.GetTempFileName();
	private static readonly DateTimeOffset Now = new(2026, 12, 31, 12, 0, 0, TimeSpan.Zero);

	[Fact]
	public void All_events_mode_includes_future_module_events_and_respects_tenant_and_user()
	{
		var tenant = Guid.NewGuid(); var user = Guid.NewGuid();
		var values = new Dictionary<string, string?> {
			["Notifications:MobilePush:Enabled"] = "true", ["Notifications:MobilePush:ProjectId"] = "stage-test",
			["Notifications:MobilePush:CredentialPath"] = _file, ["Notifications:MobilePush:TenantIds:0"] = tenant.ToString(),
			["Notifications:MobilePush:RecipientUserIds:0"] = user.ToString(), ["Notifications:MobilePush:AllEvents"] = "true",
			["Notifications:MobilePush:EventKeys:0"] = StudentNotificationEventKeys.AbsenceRecorded
		};
		var config = new FcmConfiguration(new ConfigurationBuilder().AddInMemoryCollection(values).Build());
		foreach (var eventKey in new[] { "Transport.RequestMessage", "Communication.Announcement", "Finance.FeeDue", "Future.Module.Event" })
			config.Read(tenant, user, eventKey).ShouldNotBeNull();
		config.Read(Guid.NewGuid(), user, "Future.Module.Event").ShouldBeNull();
		config.Read(tenant, Guid.NewGuid(), "Future.Module.Event").ShouldBeNull();
	}

	[Theory]
	[InlineData(429, "FcmRateLimited")]
	[InlineData(503, "FcmUnavailable")]
	[InlineData(500, "FcmInternal")]
	public async Task Fcm_temporary_rejections_are_retryable_and_honor_retry_after(int status, string code)
	{
		var handler = new Handler { OverrideStatus = (HttpStatusCode)status };
		var response = await Provider(handler).SendAsync(new("stage-test", _file), "synthetic-first", Guid.NewGuid(), 60, default);
		response.Outcome.IsTransient.ShouldBeTrue(); response.Outcome.ErrorCode.ShouldBe(code);
		response.Outcome.RetryAfter.ShouldBe(TimeSpan.FromSeconds(120)); response.InvalidToken.ShouldBeFalse();
	}

	private static FcmProviderClient Provider(Handler handler)
	{
		var auth = Substitute.For<IFcmAccessTokenSource>();
		auth.GetAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>(), Arg.Any<string?>()).Returns("synthetic-oauth");
		var http = Substitute.For<IHttpClientFactory>();
		http.CreateClient(Arg.Any<string>()).Returns(_ => new HttpClient(handler, false));
		return new(http, auth);
	}
	private sealed class Handler : HttpMessageHandler
	{
		public List<string> Tokens { get; } = [];
		public List<string> Payloads { get; } = [];
		public HttpStatusCode? OverrideStatus { get; init; }
		public Action<string>? BeforeSend { get; init; }
		protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			request.RequestUri!.AbsoluteUri.ShouldBe("https://fcm.googleapis.com/v1/projects/stage-test/messages:send");
			request.Headers.Authorization!.Parameter.ShouldBe("synthetic-oauth");
			var body = await request.Content!.ReadAsStringAsync(cancellationToken); Payloads.Add(body);
			using var json = JsonDocument.Parse(body); var token = json.RootElement.GetProperty("message").GetProperty("token").GetString()!; Tokens.Add(token);
			BeforeSend?.Invoke(token);
			if (OverrideStatus is { } status)
			{
				var response = new HttpResponseMessage(status) { Content = new StringContent("{}") };
				response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(120)); return response;
			}
			return token == "synthetic-invalid" ? new(HttpStatusCode.NotFound) { Content = new StringContent("""{"error":{"details":[{"@type":"type.googleapis.com/google.firebase.fcm.v1.FcmError","errorCode":"UNREGISTERED"}]}}""") } :
				new(HttpStatusCode.OK) { Content = new StringContent("""{"name":"projects/stage-test/messages/123"}""") };
		}
	}
	public void Dispose() => File.Delete(_file);
}
