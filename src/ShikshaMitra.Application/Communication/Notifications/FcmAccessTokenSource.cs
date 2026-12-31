using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Google.Apis.Auth.OAuth2;
using Microsoft.Extensions.Caching.Memory;
using Volo.Abp;
using Volo.Abp.Auditing;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.Communication.Notifications;

public interface IFcmAccessTokenSource
{
	Task<string> GetAsync(string projectId, string credentialPath, CancellationToken cancellationToken, string? credentialJson = null);
}

[RemoteService(false), DisableAuditing]
public sealed class FcmAccessTokenSource(IMemoryCache cache) : IFcmAccessTokenSource, ITransientDependency
{
	private const string Scope = "https://www.googleapis.com/auth/firebase.messaging";

	public async Task<string> GetAsync(string projectId, string credentialPath, CancellationToken cancellationToken, string? credentialJson = null)
	{
		var revision = credentialJson == null ? File.GetLastWriteTimeUtc(credentialPath).ToString("O") :
			Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(credentialJson)));
		var key = (nameof(FcmAccessTokenSource), projectId, credentialPath, revision);
		if (!cache.TryGetValue<GoogleCredential>(key, out var credential))
		{
			// Credentials are provided only through the server environment. Verify the
			// project, credential type and fixed Google token endpoint before loading.
			using Stream stream = credentialJson == null ? File.OpenRead(credentialPath) : new MemoryStream(Encoding.UTF8.GetBytes(credentialJson));
			using var json = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
			var root = json.RootElement;
			if (!root.TryGetProperty("project_id", out var project) || project.GetString() != projectId ||
				!root.TryGetProperty("type", out var type) || type.GetString() != "service_account" ||
				!root.TryGetProperty("token_uri", out var uri) || uri.GetString() != "https://oauth2.googleapis.com/token")
				throw new InvalidOperationException("FCM credential configuration is invalid.");
			stream.Position = 0;
			credential = CredentialFactory.FromStream<ServiceAccountCredential>(stream).WithUseJwtAccessWithScopes(false)
				.ToGoogleCredential().CreateScoped(Scope);
			cache.Set(key, credential, TimeSpan.FromHours(1));
		}
		return await credential!.UnderlyingCredential.GetAccessTokenForRequestAsync(null, cancellationToken);
	}
}
