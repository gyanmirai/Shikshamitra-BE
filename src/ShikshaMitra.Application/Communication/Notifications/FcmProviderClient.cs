using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Volo.Abp.Auditing;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.Communication.Notifications;

internal sealed record FcmProviderResult(NotificationChannelSendResult Outcome, bool InvalidToken = false);

[DisableAuditing]
public sealed class FcmProviderClient(IHttpClientFactory clients, IFcmAccessTokenSource auth) : ITransientDependency
{
	public const string HttpClientName = "FirebaseCloudMessaging";

	internal async Task<FcmProviderResult> SendAsync(FcmSettings settings, string token, Guid inboxId,
		int ttlSeconds, CancellationToken cancellationToken)
	{
		using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		timeout.CancelAfter(TimeSpan.FromSeconds(15));
		string accessToken;
		try { accessToken = await auth.GetAsync(settings.ProjectId, settings.CredentialPath, timeout.Token, settings.CredentialJson); }
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
		catch (Exception) { return Rejected("FcmAuthenticationUnavailable", true); }
		try
		{
			using var http = clients.CreateClient(HttpClientName);
			using var request = new HttpRequestMessage(HttpMethod.Post,
				$"https://fcm.googleapis.com/v1/projects/{settings.ProjectId}/messages:send");
			request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
			request.Content = JsonContent.Create(new { message = new {
				token,
				notification = new { title = "Gyanmirai", body = "You have a new school notification. Open the app for details." },
				data = new { notificationId = inboxId.ToString("D") },
				android = new { priority = "HIGH", ttl = $"{Math.Clamp(ttlSeconds, 0, 3600)}s", notification = new { tag = inboxId.ToString("N"), channel_id = "gyanmirai_school_updates" } }
			} });
			using var response = await http.SendAsync(request, HttpCompletionOption.ResponseContentRead, timeout.Token);
			string? name = null, fcmCode = null;
			try
			{
				using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(timeout.Token));
				var root = json.RootElement;
				if (root.TryGetProperty("name", out var receipt) && receipt.ValueKind == JsonValueKind.String) name = receipt.GetString();
				if (root.TryGetProperty("error", out var error) && error.TryGetProperty("details", out var details) && details.ValueKind == JsonValueKind.Array)
					fcmCode = details.EnumerateArray().Where(x => x.TryGetProperty("@type", out var type) &&
						type.GetString() == "type.googleapis.com/google.firebase.fcm.v1.FcmError")
						.Select(x => x.TryGetProperty("errorCode", out var code) ? code.GetString() : null).FirstOrDefault();
			}
			catch (JsonException) { /* Classify the HTTP status without exposing provider text. */ }
			catch (InvalidOperationException) { /* Unexpected provider response shape. */ }
			if (response.IsSuccessStatusCode)
				return string.IsNullOrWhiteSpace(name) ? Unknown() : new(new(NotificationProviderAcceptance.Accepted, name, null));
			if (fcmCode is "UNREGISTERED" or "INVALID_ARGUMENT" && response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.BadRequest)
				return new(new(NotificationProviderAcceptance.Rejected, null, "FcmInvalidToken"), true);
			return response.StatusCode switch {
				HttpStatusCode.TooManyRequests => Rejected("FcmRateLimited", true, RetryAfter(response)),
				HttpStatusCode.ServiceUnavailable => Rejected("FcmUnavailable", true, RetryAfter(response)),
				HttpStatusCode.InternalServerError => Rejected("FcmInternal", true, RetryAfter(response)),
				HttpStatusCode.Unauthorized => Rejected("FcmAuthenticationUnavailable", true),
				_ => Rejected("FcmProviderRejected")
			};
		}
		catch (Exception error) when (error is HttpRequestException || error is OperationCanceledException && !cancellationToken.IsCancellationRequested)
		{
			return Unknown();
		}
	}

	private static TimeSpan? RetryAfter(HttpResponseMessage response)
	{
		var delay = response.Headers.RetryAfter?.Delta ?? response.Headers.RetryAfter?.Date - DateTimeOffset.UtcNow;
		return delay > TimeSpan.Zero ? delay : null;
	}

	private static FcmProviderResult Rejected(string code, bool transient = false, TimeSpan? retry = null) =>
		new(new(NotificationProviderAcceptance.Rejected, null, code, transient, retry));

	private static FcmProviderResult Unknown() => new(new(NotificationProviderAcceptance.UnknownAcceptance, null, NotificationErrorCodes.UnknownAcceptance));
}
