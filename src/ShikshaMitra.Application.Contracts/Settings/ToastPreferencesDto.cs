using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using FluentValidation;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.Settings;

public sealed record ToastPreferencesDto(string Position, string ButtonMode,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] int? DisplayTimeMs);

public sealed record ToastPreferencesResponseDto(ToastPreferencesDto Toast);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class UpdateToastPreferencesDto
{
	public ToastPreferencesPatchDto? Toast { get; init; }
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
		RuleFor(input => input.Toast).NotNull().SetValidator(new ToastPreferencesPatchDtoValidator());
	}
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
