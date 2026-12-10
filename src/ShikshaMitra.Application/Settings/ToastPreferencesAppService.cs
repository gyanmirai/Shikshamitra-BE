using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.SettingManagement;
using Volo.Abp.Settings;
using Volo.Abp.Uow;

namespace ShikshaMitra.Settings;

[Authorize, RemoteService(false)]
public class ToastPreferencesAppService(
	ISettingManager settings,
	ISettingRepository repository,
	IToastPreferenceWriteLock writeLock) : ApplicationService, IToastPreferencesAppService
{
	public virtual async Task<ToastPreferencesResponseDto> GetAsync() =>
		await ReadAsync(RequireUser());

	[UnitOfWork(true)]
	public virtual async Task<ToastPreferencesResponseDto> UpdateAsync(UpdateToastPreferencesDto input)
	{
		var userId = RequireUser();
		await writeLock.AcquireAsync(userId);
		var saved = await ReadAsync(userId, includeDefaults: false);
		var toast = saved.Toast;

		if (input.Toast is { } patch)
		{
			var position = ReadText(patch.Position);
			var buttons = ReadText(patch.ButtonMode);
			var display = patch.DisplayTimeMs.ValueKind switch
			{
				JsonValueKind.Null => ToastPreferenceSettings.UntilDismissed,
				JsonValueKind.Number => patch.DisplayTimeMs.GetInt32().ToString(CultureInfo.InvariantCulture),
				_ => null
			};

			await WriteAsync(userId, ToastPreferenceSettings.Position, position);
			await WriteAsync(userId, ToastPreferenceSettings.ButtonMode, buttons);
			await WriteAsync(userId, ToastPreferenceSettings.DisplayTime, display);
			toast = new(position ?? toast.Position, buttons ?? toast.ButtonMode,
				display is null ? toast.DisplayTimeMs : ParseDisplayTime(display));
		}

		var rules = new Dictionary<string, NotificationRuleDto>(saved.Notifications);
		if (input.Notifications is { } notifications)
		{
			foreach (var (severity, rulePatch) in notifications)
			{
				var notificationPatch = rulePatch!;
				var prior = rules.GetValueOrDefault(severity) ?? DefaultRule(toast);
				var next = prior with
				{
					Presentation = ReadText(notificationPatch.Presentation) ?? prior.Presentation,
					ToastPosition = ReadText(notificationPatch.ToastPosition) ?? prior.ToastPosition,
					ToastButtonMode = ReadText(notificationPatch.ToastButtonMode) ?? prior.ToastButtonMode,
					ToastDisplayTimeMs = notificationPatch.ToastDisplayTimeMs.ValueKind switch
					{
						JsonValueKind.Null => null,
						JsonValueKind.Number => notificationPatch.ToastDisplayTimeMs.GetInt32(),
						_ => prior.ToastDisplayTimeMs
					},
					DialogPosition = ReadText(notificationPatch.DialogPosition) ?? prior.DialogPosition,
					DialogButtonMode = ReadText(notificationPatch.DialogButtonMode) ?? prior.DialogButtonMode
				};
				await WriteAsync(userId, ToastPreferenceSettings.Notification(severity),
					JsonSerializer.Serialize(next, JsonSerializerOptions.Web));
				rules[severity] = next;
			}
		}

		return WithDefaults(toast, rules);
	}

	private Guid RequireUser() => CurrentUser.Id ?? throw new AbpAuthorizationException();

	private async Task<ToastPreferencesResponseDto> ReadAsync(Guid userId, bool includeDefaults = true)
	{
		var stored = await repository.GetListAsync(UserSettingValueProvider.ProviderName, userId.ToString());
		var position = stored.Find(setting => setting.Name == ToastPreferenceSettings.Position)?.Value;
		var buttons = stored.Find(setting => setting.Name == ToastPreferenceSettings.ButtonMode)?.Value;
		var time = stored.Find(setting => setting.Name == ToastPreferenceSettings.DisplayTime)?.Value;
		var toast = new ToastPreferencesDto(
			ToastPreferenceSettings.IsPosition(position) ? position! : ToastPreferenceSettings.DefaultPosition,
			ToastPreferenceSettings.IsButtonMode(buttons) ? buttons! : ToastPreferenceSettings.DefaultButtonMode,
			ParseDisplayTime(time));
		var rules = new Dictionary<string, NotificationRuleDto>();
		foreach (var severity in ToastPreferenceSettings.Severities)
		{
			var json = stored.Find(setting => setting.Name == ToastPreferenceSettings.Notification(severity))?.Value;
			if (json is not null && JsonSerializer.Deserialize<NotificationRuleDto>(json, JsonSerializerOptions.Web) is { } rule)
				rules.Add(severity, rule);
		}
		return includeDefaults ? WithDefaults(toast, rules) : new(toast, rules);
	}

	private static ToastPreferencesResponseDto WithDefaults(ToastPreferencesDto toast, Dictionary<string, NotificationRuleDto> rules) =>
		new(toast, ToastPreferenceSettings.Severities.ToDictionary(severity => severity,
			severity => rules.GetValueOrDefault(severity) ?? DefaultRule(toast)));

	private static NotificationRuleDto DefaultRule(ToastPreferencesDto toast) =>
		new("toast", toast.Position, toast.ButtonMode, toast.DisplayTimeMs, "middle-center", "ok-and-cancel");

	private static string? ReadText(JsonElement value) =>
		value.ValueKind == JsonValueKind.String ? value.GetString() : null;

	private Task WriteAsync(Guid userId, string name, string? value) =>
		value is null ? Task.CompletedTask : settings.SetForUserAsync(userId, name, value, forceToSet: true);

	private static int? ParseDisplayTime(string? value) =>
		value == ToastPreferenceSettings.UntilDismissed ? null :
			int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var time) &&
			ToastPreferenceSettings.IsDisplayTime(time) ? time : ToastPreferenceSettings.DefaultDisplayTime;
}
