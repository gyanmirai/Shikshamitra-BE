using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using NSubstitute;
using OpenIddict.Abstractions;
using OpenIddict.Server;
using ShikshaMitra.Middleware;
using Shouldly;
using Xunit;

namespace ShikshaMitra.Security;

public class UserSessionProof_Tests
{
	private const string Claim = "sm_session";
	private readonly EphemeralDataProtectionProvider protection = new();
	private static ClaimsPrincipal Principal() => new(new ClaimsIdentity());
	private static readonly Guid Account = Guid.NewGuid();
	private static readonly Guid School = Guid.NewGuid();

	private UserSessionProof Proof(int hours = 12, IOpenIddictApplicationManager? applications = null)
	{
		var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> {
			["Security:SessionMaxHours"] = hours.ToString()
		}).Build();
		var options = Substitute.For<IOptionsMonitor<OpenIddictServerOptions>>();
		options.CurrentValue.Returns(new OpenIddictServerOptions {
			AccessTokenLifetime = TimeSpan.FromMinutes(5),
			RefreshTokenLifetime = TimeSpan.FromDays(14)
		});
		return new UserSessionProof(protection, configuration, options, applications ?? Substitute.For<IOpenIddictApplicationManager>());
	}

	[Fact]
	public async Task Session_is_bound_to_the_account_school_and_security_stamp()
	{
		var proof = Proof();
		var principal = Principal();
		await proof.IssueAsync(principal, Account, School, "original");
		UserSessionProof.IsPresent(principal).ShouldBeTrue();
		proof.IsVerified(principal, Account, School, "original").ShouldBeTrue();
		proof.IsVerified(principal, Account, School, "changed").ShouldBeFalse();
		proof.IsVerified(principal, Guid.NewGuid(), School, "original").ShouldBeFalse();
		proof.IsVerified(principal, Account, null, "original").ShouldBeFalse();
		proof.IsVerified(principal, Account, School, null).ShouldBeFalse();
	}

	[Fact]
	public async Task Refresh_preserves_the_original_proof_and_cannot_extend_token_lifetimes()
	{
		var proof = Proof(12);
		var principal = Principal();
		await proof.IssueAsync(principal, Account, School, "original");
		var ticket = principal.FindFirst(Claim)!.Value;
		var access = principal.GetAccessTokenLifetime()!.Value;
		var refresh = principal.GetRefreshTokenLifetime()!.Value;
		access.ShouldBe(TimeSpan.FromMinutes(5));
		refresh.ShouldBeLessThanOrEqualTo(TimeSpan.FromHours(12));
		refresh.ShouldBeGreaterThan(TimeSpan.FromHours(11));
		await proof.ContinueAsync(principal);
		principal.FindFirst(Claim)!.Value.ShouldBe(ticket);
		principal.GetAccessTokenLifetime()!.Value.ShouldBeLessThanOrEqualTo(access);
		principal.GetRefreshTokenLifetime()!.Value.ShouldBeLessThanOrEqualTo(refresh);
		principal.FindFirst(Claim)!.HasDestination(OpenIddictConstants.Destinations.AccessToken).ShouldBeTrue();
	}

	[Fact]
	public async Task Expired_missing_and_malformed_proofs_cannot_be_renewed()
	{
		var proof = Proof();
		var principal = Principal();
		proof.IsVerified(principal, Account, School, "original").ShouldBeFalse();
		await Should.ThrowAsync<InvalidOperationException>(() => proof.ContinueAsync(principal));

		var protector = protection.CreateProtector("ShikshaMitra.UserSession.v1").ToTimeLimitedDataProtector();
		principal.SetClaim(Claim, protector.Protect($"{School:N}/{Account:N}/original", DateTimeOffset.UtcNow.AddMinutes(-1)));
		proof.IsVerified(principal, Account, School, "original").ShouldBeFalse();
		await Should.ThrowAsync<InvalidOperationException>(() => proof.ContinueAsync(principal));

		principal.SetClaim(Claim, "invalid!ticket");
		proof.IsVerified(principal, Account, School, "original").ShouldBeFalse();
	}

	[Theory]
	[InlineData(0, 1)]
	[InlineData(100, 24)]
	public async Task Session_configuration_is_bounded(int configured, int maximum)
	{
		var proof = Proof(configured);
		var principal = Principal();
		await proof.IssueAsync(principal, Account, School, "original");
		var duration = principal.GetRefreshTokenLifetime()!.Value;
		duration.ShouldBeLessThanOrEqualTo(TimeSpan.FromHours(maximum));
		duration.ShouldBeGreaterThan(TimeSpan.FromHours(maximum) - TimeSpan.FromMinutes(1));
	}

	[Fact]
	public async Task Cached_browser_authentication_cannot_issue_a_session_after_stamp_rotation()
	{
		var proof = Proof();
		var principal = Principal();
		const string authenticatedStamp = "original";
		var currentStamp = authenticatedStamp;
		var authenticated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var issuing = Task.Run(async () =>
		{
			// Model an authorization request that already authenticated its cookie.
			authenticated.SetResult();
			await resume.Task;
			await proof.IssueBrowserAsync(principal, Account, School, currentStamp, authenticatedStamp, DateTimeOffset.UtcNow.AddMinutes(10));
		});
		await authenticated.Task;
		currentStamp = "rotated";
		resume.SetResult();
		await Should.ThrowAsync<InvalidOperationException>(() => issuing);
		UserSessionProof.IsPresent(principal).ShouldBeFalse();
		await proof.IssueBrowserAsync(principal, Account, School, currentStamp, currentStamp, DateTimeOffset.UtcNow.AddMinutes(10));
		proof.IsVerified(principal, Account, School, currentStamp).ShouldBeTrue();
	}

	[Fact]
	public async Task Authorization_code_session_cannot_outlive_the_authenticated_browser_deadline()
	{
		var proof = Proof();
		var principal = Principal();
		var deadline = DateTimeOffset.UtcNow.AddMinutes(1);
		await proof.IssueAsync(principal, Account, School, "original", maximumExpiry: deadline);
		principal.GetAccessTokenLifetime()!.Value.ShouldBeLessThanOrEqualTo(TimeSpan.FromMinutes(1));
		principal.GetRefreshTokenLifetime()!.Value.ShouldBeLessThanOrEqualTo(TimeSpan.FromMinutes(1));
		await proof.ContinueAsync(principal);
		principal.GetRefreshTokenLifetime()!.Value.ShouldBeLessThanOrEqualTo(TimeSpan.FromMinutes(1));
		await Should.ThrowAsync<InvalidOperationException>(() => proof.IssueAsync(Principal(), Account, School, "original",
			maximumExpiry: DateTimeOffset.UtcNow.AddMinutes(-1)));
	}

	[Fact]
	public async Task Client_specific_shorter_token_lifetimes_are_preserved()
	{
		var applications = Substitute.For<IOpenIddictApplicationManager>();
		var app = new object();
		applications.FindByClientIdAsync("short-client").Returns(app);
		applications.GetSettingsAsync(app).Returns(ImmutableDictionary<string, string>.Empty
			.Add(OpenIddictConstants.Settings.TokenLifetimes.AccessToken, "00:01:00")
			.Add(OpenIddictConstants.Settings.TokenLifetimes.RefreshToken, "00:30:00"));
		var proof = Proof(applications: applications);
		var principal = Principal();
		await proof.IssueAsync(principal, Account, School, "original", "short-client");
		principal.GetAccessTokenLifetime()!.Value.ShouldBe(TimeSpan.FromMinutes(1));
		principal.GetRefreshTokenLifetime()!.Value.ShouldBe(TimeSpan.FromMinutes(30));
	}
}
