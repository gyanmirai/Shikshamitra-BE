using System;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.Tasks;
using Shouldly;
using Volo.Abp.Authorization;
using Volo.Abp.Security.Claims;
using Volo.Abp.Validation;
using Xunit;

namespace ShikshaMitra.Settings;

public class ToastPreferencesTests : ShikshaMitraApplicationTestBase<ShikshaMitraApplicationTestModule>
{
	[Fact]
	public async Task Partial_patches_preserve_preferences_and_are_private_to_the_signed_in_user()
	{
		var service = GetRequiredService<IToastPreferencesAppService>();
		using (SignIn())
		{
			(await service.GetAsync()).Toast.ShouldBe(new ToastPreferencesDto("bottom-end", "ok-and-cancel", 5000));
			await service.UpdateAsync(Parse("""{"toast":{"buttonMode":"cancel-only"}}"""));
			await service.UpdateAsync(Parse("""{"toast":{"displayTimeMs":null}}"""));
			var saved = await service.UpdateAsync(Parse("""{"toast":{"position":"middle-center"}}"""));
			saved.Toast.ShouldBe(new ToastPreferencesDto("middle-center", "cancel-only", null));
			(await service.GetAsync()).Toast.ShouldBe(saved.Toast);
		}

		using (SignIn())
			(await service.GetAsync()).Toast.ShouldBe(new ToastPreferencesDto("bottom-end", "ok-and-cancel", 5000));
	}

	[Theory]
	[InlineData("""{"toast":{}}""")]
	[InlineData("""{"toast":{"buttonMode":"cancel-only","displayTimeMs":-1}}""")]
	[InlineData("""{"toast":{"position":null}}""")]
	public async Task Invalid_patches_do_not_write_any_field(string json)
	{
		using var user = SignIn();
		var service = GetRequiredService<IToastPreferencesAppService>();

		await Should.ThrowAsync<AbpValidationException>(() => service.UpdateAsync(Parse(json)));
		(await service.GetAsync()).Toast.ButtonMode.ShouldBe("ok-and-cancel");
	}

	[Fact]
	public async Task Notification_patches_preserve_other_formats_and_severities()
	{
		using var user = SignIn();
		var service = GetRequiredService<IToastPreferencesAppService>();
		await service.UpdateAsync(Parse("""{"toast":{"position":"top-start","displayTimeMs":null}}"""));
		var initial = await service.GetAsync();
		initial.Notifications["success"].ToastPosition.ShouldBe("top-start");
		initial.Notifications["info"].ToastDisplayTimeMs.ShouldBeNull();

		await service.UpdateAsync(Parse("""{"notifications":{"error":{"presentation":"dialog","dialogButtonMode":"ok-only"},"success":{"toastDisplayTimeMs":15000}}}"""));
		await service.UpdateAsync(Parse("""{"notifications":{"error":{"dialogPosition":"bottom-end"}}}"""));
		var saved = await service.GetAsync();
		saved.Notifications["error"].Presentation.ShouldBe("dialog");
		saved.Notifications["error"].DialogButtonMode.ShouldBe("ok-only");
		saved.Notifications["error"].DialogPosition.ShouldBe("bottom-end");
		saved.Notifications["error"].ToastDisplayTimeMs.ShouldBeNull();
		saved.Notifications["success"].ToastDisplayTimeMs.ShouldBe(15000);
		saved.Notifications["info"].ToastPosition.ShouldBe("top-start");
	}

	[Theory]
	[InlineData("""{"notifications":{"error":{"dialogButtonMode":"none"}}}""")]
	[InlineData("""{"notifications":{"unknown":{"presentation":"dialog"}}}""")]
	public async Task Invalid_notification_patches_are_rejected(string json)
	{
		using var user = SignIn();
		await Should.ThrowAsync<AbpValidationException>(() =>
			GetRequiredService<IToastPreferencesAppService>().UpdateAsync(Parse(json)));
	}

	[Fact]
	public async Task The_first_request_can_patch_a_preference_before_its_initial_read()
	{
		using var user = SignIn();
		var service = GetRequiredService<IToastPreferencesAppService>();

		await service.UpdateAsync(Parse("""{"toast":{"displayTimeMs":null}}"""));

		(await service.GetAsync()).Toast.ShouldBe(new ToastPreferencesDto("bottom-end", "ok-and-cancel", null));
	}

	[Fact]
	public async Task An_anonymous_session_cannot_read_or_update_preferences()
	{
		using var anonymous = GetRequiredService<ICurrentPrincipalAccessor>().Change(new ClaimsPrincipal(new ClaimsIdentity()));
		var service = GetRequiredService<IToastPreferencesAppService>();

		await Should.ThrowAsync<AbpAuthorizationException>(() => service.GetAsync());
		await Should.ThrowAsync<AbpAuthorizationException>(() => service.UpdateAsync(Parse("""{"toast":{"position":"top-end"}}""")));
	}

	[Fact]
	public void Unknown_toast_fields_are_rejected() =>
		Should.Throw<JsonException>(() => Parse("""{"toast":{"userId":"other","position":"top-end"}}"""));

	private IDisposable SignIn() => GetRequiredService<ICurrentPrincipalAccessor>().Change(
		new ClaimsPrincipal(new ClaimsIdentity([new Claim(AbpClaimTypes.UserId, Guid.NewGuid().ToString())], "Test")));

	private static UpdateToastPreferencesDto Parse(string json) =>
		JsonSerializer.Deserialize<UpdateToastPreferencesDto>(json, JsonSerializerOptions.Web)!;
}
