using System;
using System.Globalization;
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
		new(await ReadAsync(RequireUser()));

	[UnitOfWork(true)]
	public virtual async Task<ToastPreferencesResponseDto> UpdateAsync(UpdateToastPreferencesDto input)
	{
		var userId = RequireUser();
		var patch = input.Toast!;
		await writeLock.AcquireAsync(userId);
		var saved = await ReadAsync(userId);

		// Independent setting keys let patches to different fields compose in storage.
		var position = patch.Position.ValueKind == JsonValueKind.String ? patch.Position.GetString() : null;
		var buttons = patch.ButtonMode.ValueKind == JsonValueKind.String ? patch.ButtonMode.GetString() : null;
		var display = patch.DisplayTimeMs.ValueKind switch
		{
			JsonValueKind.Null => ToastPreferenceSettings.UntilDismissed,
			JsonValueKind.Number => patch.DisplayTimeMs.GetInt32().ToString(CultureInfo.InvariantCulture),
			_ => null
		};

		await WriteAsync(userId, ToastPreferenceSettings.Position, position);
		await WriteAsync(userId, ToastPreferenceSettings.ButtonMode, buttons);
		await WriteAsync(userId, ToastPreferenceSettings.DisplayTime, display);

		return new(saved with
		{
			Position = position ?? saved.Position,
			ButtonMode = buttons ?? saved.ButtonMode,
			DisplayTimeMs = display is null ? saved.DisplayTimeMs : ParseDisplayTime(display)
		});
	}

	private Guid RequireUser() => CurrentUser.Id ?? throw new AbpAuthorizationException();

	private async Task<ToastPreferencesDto> ReadAsync(Guid userId)
	{
		var stored = await repository.GetListAsync(UserSettingValueProvider.ProviderName, userId.ToString());
		var position = stored.Find(setting => setting.Name == ToastPreferenceSettings.Position)?.Value;
		var buttons = stored.Find(setting => setting.Name == ToastPreferenceSettings.ButtonMode)?.Value;
		var time = stored.Find(setting => setting.Name == ToastPreferenceSettings.DisplayTime)?.Value;
		return new(
			ToastPreferenceSettings.IsPosition(position) ? position! : ToastPreferenceSettings.DefaultPosition,
			ToastPreferenceSettings.IsButtonMode(buttons) ? buttons! : ToastPreferenceSettings.DefaultButtonMode,
			ParseDisplayTime(time));
	}

	private Task WriteAsync(Guid userId, string name, string? value) =>
		value is null ? Task.CompletedTask : settings.SetForUserAsync(userId, name, value, forceToSet: true);

	private static int? ParseDisplayTime(string? value) =>
		value == ToastPreferenceSettings.UntilDismissed ? null :
			int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var time) &&
			ToastPreferenceSettings.IsDisplayTime(time) ? time : ToastPreferenceSettings.DefaultDisplayTime;
}
