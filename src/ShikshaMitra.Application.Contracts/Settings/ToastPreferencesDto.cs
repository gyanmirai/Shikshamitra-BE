using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using FluentValidation;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.Settings;

public sealed record ToastPreferencesDto(string Position, string ButtonMode,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] int? DisplayTimeMs);

public sealed record NotificationRuleDto(string Presentation, string ToastPosition, string ToastButtonMode,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] int? ToastDisplayTimeMs,
	string DialogPosition, string DialogButtonMode);

public sealed record ToastPreferencesResponseDto(
	ToastPreferencesDto Toast, IReadOnlyDictionary<string, NotificationRuleDto> Notifications);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class UpdateToastPreferencesDto
{
	public ToastPreferencesPatchDto? Toast { get; init; }
	public Dictionary<string, NotificationRulePatchDto?>? Notifications { get; init; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class NotificationRulePatchDto
{
	public JsonElement Presentation { get; init; }
	public JsonElement ToastPosition { get; init; }
	public JsonElement ToastButtonMode { get; init; }
	public JsonElement ToastDisplayTimeMs { get; init; }
	public JsonElement DialogPosition { get; init; }
	public JsonElement DialogButtonMode { get; init; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class ToastPreferencesPatchDto
{
	// Undefined means the member was omitted. An explicit null is a display-time choice.
	public JsonElement Position { get; init; }
	public JsonElement ButtonMode { get; init; }
	public JsonElement DisplayTimeMs { get; init; }
}

public sealed class UpdateToastPreferencesDtoValidator : AbstractValidator<UpdateToastPreferencesDto>
{
	public UpdateToastPreferencesDtoValidator()
	{
		RuleFor(input => input).Must(input => input.Toast is not null || input.Notifications is { Count: > 0 })
			.WithMessage("Choose at least one notification preference.");
		RuleFor(input => input.Toast).SetValidator(new ToastPreferencesPatchDtoValidator());
		RuleForEach(input => input.Notifications).ChildRules(rule =>
		{
			rule.RuleFor(entry => entry.Key).Must(ToastPreferenceSettings.Severities.Contains)
				.WithMessage("Choose a supported notification type.");
			rule.RuleFor(entry => entry.Value).NotNull().SetValidator(new NotificationRulePatchValidator());
		});
	}
}

public sealed class NotificationRulePatchValidator : AbstractValidator<NotificationRulePatchDto?>
{
	public NotificationRulePatchValidator()
	{
		RuleFor(rule => rule).Must(rule => rule is not null &&
			(rule.Presentation.ValueKind != JsonValueKind.Undefined ||
			 rule.ToastPosition.ValueKind != JsonValueKind.Undefined ||
			 rule.ToastButtonMode.ValueKind != JsonValueKind.Undefined ||
			 rule.ToastDisplayTimeMs.ValueKind != JsonValueKind.Undefined ||
			 rule.DialogPosition.ValueKind != JsonValueKind.Undefined ||
			 rule.DialogButtonMode.ValueKind != JsonValueKind.Undefined))
			.WithMessage("Choose at least one setting for this notification type.");
		RuleFor(rule => rule!.Presentation).Must(value => ValidText(value, text => text is "toast" or "dialog"));
		RuleFor(rule => rule!.ToastPosition).Must(value => ValidText(value, ToastPreferenceSettings.IsPosition));
		RuleFor(rule => rule!.ToastButtonMode).Must(value => ValidText(value, ToastPreferenceSettings.IsButtonMode));
		RuleFor(rule => rule!.DialogPosition).Must(value => ValidText(value, ToastPreferenceSettings.IsPosition));
		RuleFor(rule => rule!.DialogButtonMode).Must(value => ValidText(value, text => text is "ok-only" or "cancel-only" or "ok-and-cancel"));
		RuleFor(rule => rule!.ToastDisplayTimeMs).Must(value => value.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null ||
			(value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var time) && ToastPreferenceSettings.IsDisplayTime(time)));
	}

	private static bool ValidText(JsonElement value, Func<string?, bool> valid) =>
		value.ValueKind == JsonValueKind.Undefined ||
		(value.ValueKind == JsonValueKind.String && valid(value.GetString()));
}

public sealed class ToastPreferencesPatchDtoValidator : AbstractValidator<ToastPreferencesPatchDto?>
{
	public ToastPreferencesPatchDtoValidator()
	{
		RuleFor(input => input).Must(input => input is not null &&
			(input.Position.ValueKind != JsonValueKind.Undefined || input.ButtonMode.ValueKind != JsonValueKind.Undefined ||
			 input.DisplayTimeMs.ValueKind != JsonValueKind.Undefined))
			.WithMessage("Choose at least one toast preference.");

		When(input => input is not null, () =>
		{
			RuleFor(input => input!.Position).Must(value => value.ValueKind == JsonValueKind.Undefined ||
				(value.ValueKind == JsonValueKind.String && ToastPreferenceSettings.IsPosition(value.GetString())))
				.WithMessage("Choose a supported toast position.");
			RuleFor(input => input!.ButtonMode).Must(value => value.ValueKind == JsonValueKind.Undefined ||
				(value.ValueKind == JsonValueKind.String && ToastPreferenceSettings.IsButtonMode(value.GetString())))
				.WithMessage("Choose a supported toast button mode.");
			RuleFor(input => input!.DisplayTimeMs).Must(value => value.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null ||
				(value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var time) && ToastPreferenceSettings.IsDisplayTime(time)))
				.WithMessage("Choose 5, 10, or 15 seconds, or Until dismissed.");
		});
	}
}

public interface IToastPreferencesAppService : IApplicationService
{
	Task<ToastPreferencesResponseDto> GetAsync();
	Task<ToastPreferencesResponseDto> UpdateAsync(UpdateToastPreferencesDto input);
}
