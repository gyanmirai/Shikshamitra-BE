using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using Volo.Abp;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.HttpApi.Controllers.Student.Enrollment.Admissions;

public interface IPublicInquiryCaptcha
{
	string? GetSiteKey(HttpContext context);
	Task VerifyAsync(HttpContext context);
}

[ExposeServices(typeof(IPublicInquiryCaptcha))]
public sealed class PublicInquiryTurnstile(IConfiguration configuration, IHostEnvironment environment, IHttpClientFactory clients)
	: IPublicInquiryCaptcha, ITransientDependency
{
	public const string ClientName = "PublicInquiryTurnstile";
	public const string TokenHeader = "X-Turnstile-Token";
	public const string ActionName = "public_inquiry";
	private const string VerificationUrl = "https://challenges.cloudflare.com/turnstile/v0/siteverify";
	private const string LocalSiteKey = "1x00000000000000000000AA";
	private const string LocalSecretKey = "1x0000000000000000000000000000000AA";
	private const string Section = "PublicInquiryTurnstile";

	private sealed record Settings(string SiteKey, string SecretKey, string[] AllowedHosts, bool LocalTest);
	private sealed record VerificationResult(
		[property: JsonPropertyName("success")] bool Success,
		[property: JsonPropertyName("hostname")] string? Hostname,
		[property: JsonPropertyName("action")] string? Action,
		[property: JsonPropertyName("error-codes")] string[]? ErrorCodes);

	public string? GetSiteKey(HttpContext context) => ResolveSettings(context)?.SiteKey;

	public async Task VerifyAsync(HttpContext context)
	{
		var settings = ResolveSettings(context) ?? throw Unavailable();
		if (!context.Request.Headers.TryGetValue(TokenHeader, out var values) || values.Count != 1 || string.IsNullOrWhiteSpace(values[0]))
			throw new BusinessException(PublicInquiryCaptchaErrorCodes.Required, "Complete the security check before submitting your inquiry.");
		var token = values[0]!;
		if (token.Length > 2048) throw Invalid();

		VerificationResult? result;
		try
		{
			using var client = clients.CreateClient(ClientName);
			using var response = await client.PostAsJsonAsync(VerificationUrl,
				new { secret = settings.SecretKey, response = token }, context.RequestAborted);
			if (!response.IsSuccessStatusCode) throw Unavailable();
			result = await response.Content.ReadFromJsonAsync<VerificationResult>(cancellationToken: context.RequestAborted);
		}
		catch (HttpRequestException) { throw Unavailable(); }
		catch (OperationCanceledException) when (!context.RequestAborted.IsCancellationRequested) { throw Unavailable(); }
		catch (JsonException) { throw Unavailable(); }
		catch (NotSupportedException) { throw Unavailable(); }
		if (result == null) throw Unavailable();
		if (result.ErrorCodes?.Any(code => code is "internal-error" or "missing-input-secret" or "invalid-input-secret") == true)
			throw Unavailable();
		if (!result.Success) throw Invalid();
		// Local test responses have a documented dummy hostname and omit the action.
		if (settings.LocalTest)
		{
			if (!string.Equals(result.Hostname, "example.com", StringComparison.OrdinalIgnoreCase)) throw Invalid();
		}
		else if (!string.Equals(result.Action, ActionName, StringComparison.Ordinal) || result.Hostname == null ||
			!settings.AllowedHosts.Contains(result.Hostname, StringComparer.OrdinalIgnoreCase)) throw Invalid();
	}

	private Settings? ResolveSettings(HttpContext context)
	{
		var section = configuration.GetSection(Section);
		var siteKey = section["SiteKey"]?.Trim();
		var secretKey = section["SecretKey"]?.Trim();
		if (string.IsNullOrEmpty(siteKey) && string.IsNullOrEmpty(secretKey) && environment.IsDevelopment() &&
			section.GetValue<bool>("UseTestKeys") && context.Connection.RemoteIpAddress is { } ip && IPAddress.IsLoopback(ip) &&
			(context.Request.Host.Host is "localhost" or "127.0.0.1" or "[::1]" or "::1"))
			return new(LocalSiteKey, LocalSecretKey, [], true);
		var allowedHosts = (section.GetSection("AllowedHostnames").Get<string[]>() ?? [])
			.Where(host => !string.IsNullOrWhiteSpace(host)).Select(host => host.Trim()).ToArray();
		if (string.IsNullOrEmpty(siteKey) || string.IsNullOrEmpty(secretKey) || allowedHosts.Length == 0 || IsTestKey(siteKey) || IsTestKey(secretKey))
			return null;
		return new(siteKey, secretKey, allowedHosts, false);
	}

	private static bool IsTestKey(string key) => key.StartsWith("1x000000", StringComparison.Ordinal) ||
		key.StartsWith("2x000000", StringComparison.Ordinal) || key.StartsWith("3x000000", StringComparison.Ordinal);
	private static BusinessException Invalid() => new(PublicInquiryCaptchaErrorCodes.Invalid, "The security check expired or could not be verified. Complete it again and retry.");
	private static BusinessException Unavailable() => new(PublicInquiryCaptchaErrorCodes.Unavailable, "The security check is temporarily unavailable. Please try again later.");
}
