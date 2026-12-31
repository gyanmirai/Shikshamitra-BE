using System;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.Caching.Memory;
using NSubstitute;
using Shouldly;
using Xunit;

namespace ShikshaMitra.Communication.Notifications;

public sealed class FcmStagingFactAttribute : FactAttribute
{
	public FcmStagingFactAttribute()
	{
		if (Environment.GetEnvironmentVariable("SHIKSHAMITRA_FCM_STAGING_SMOKE") != "1")
			Skip = "Explicitly enable the staging FCM smoke test with dedicated device tokens.";
	}
}

public sealed class FcmStagingSmoke_Tests
{
	[FcmStagingFact]
	public async Task Sends_a_generic_test_notification_to_each_supplied_staging_device()
	{
		var path = Environment.GetEnvironmentVariable("SHIKSHAMITRA_FCM_STAGING_CREDENTIAL_PATH") ?? throw new InvalidOperationException("Missing staging credential path.");
		var tokens = JsonSerializer.Deserialize<string[]>(Environment.GetEnvironmentVariable("SHIKSHAMITRA_FCM_STAGING_DEVICE_TOKENS") ?? "[]") ?? [];
		if (tokens.Length is < 1 or > 2 || tokens.Any(string.IsNullOrWhiteSpace) || tokens.Distinct().Count() != tokens.Length)
			throw new InvalidOperationException("Provide one or two distinct staging test device tokens.");
		using var cache = new MemoryCache(new MemoryCacheOptions());
		var clients = Substitute.For<IHttpClientFactory>();
		clients.CreateClient(Arg.Any<string>()).Returns(_ => new HttpClient());
		var provider = new FcmProviderClient(clients, new FcmAccessTokenSource(cache));
		if (tokens.Length == 2)
		{
			// Use the actual fan-out and sender for two installations of one synthetic
			// account, keeping the staging school database outside this smoke test.
			using var fixture = new MobilePushDelivery_Tests();
			await fixture.VerifyLiveFanoutAsync(new("gyanmirai-edba2", path), tokens, provider);
			return;
		}
		foreach (var token in tokens)
		{
			var result = await provider.SendAsync(new("gyanmirai-edba2", path), token, Guid.NewGuid(), 120, default);
			result.Outcome.Acceptance.ShouldBe(NotificationProviderAcceptance.Accepted, result.Outcome.ErrorCode);
		}
	}
}
