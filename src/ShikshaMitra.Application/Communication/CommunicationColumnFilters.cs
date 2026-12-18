using System;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using Volo.Abp;

namespace ShikshaMitra.Application.Communication;

internal sealed record CommunicationColumnFilter(string Column, string Type, JsonElement Value)
{
	private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

	internal static CommunicationColumnFilter[][] Read(string? json, params string[] allowedColumns)
	{
		if (string.IsNullOrWhiteSpace(json)) return [];
		try
		{
			var filters = json.Length <= 8192
				? JsonSerializer.Deserialize<CommunicationColumnFilter[]>(json, JsonOptions)
				: null;
			if (filters is { Length: <= 32 } && filters.All(item =>
				item is not null && allowedColumns.Contains(item.Column) &&
				item.Type is "contains" or "equals" or "startsWith" or "endsWith" or
					"after" or "before" or "between" or "greaterThan" or "lessThan"))
				return filters.GroupBy(item => item.Column).Select(group => group.ToArray()).ToArray();
		}
		catch (JsonException)
		{
			// Reject malformed filters rather than silently returning an unfiltered result.
		}

		throw new UserFriendlyException("Choose valid column filters.");
	}

	internal bool Text(string? value)
	{
		if (string.IsNullOrWhiteSpace(value) || TextValue is not { Length: > 0 } term) return false;
		return Type switch
		{
			"contains" => value.Contains(term, StringComparison.OrdinalIgnoreCase),
			"equals" => value.Equals(term, StringComparison.OrdinalIgnoreCase),
			"startsWith" => value.StartsWith(term, StringComparison.OrdinalIgnoreCase),
			"endsWith" => value.EndsWith(term, StringComparison.OrdinalIgnoreCase),
			_ => false
		};
	}

	internal bool Date(DateTimeOffset? value, TimeZoneInfo zone)
	{
		if (!value.HasValue || !DateTime.TryParseExact(TextValue, "dd-MM-yyyy HH:mm",
			CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) return false;
		var local = TimeZoneInfo.ConvertTime(value.Value, zone).DateTime;
		var minute = local.AddTicks(-(local.Ticks % TimeSpan.TicksPerMinute));
		return Type switch
		{
			"equals" => minute == date,
			"after" => minute >= date,
			"before" => minute <= date,
			_ => false
		};
	}

	internal bool Number(int value)
	{
		if (Type == "between")
			return Value.ValueKind == JsonValueKind.Object &&
				Value.TryGetProperty("min", out var min) && Value.TryGetProperty("max", out var max) &&
				TryNumber(min, out var lower) && TryNumber(max, out var upper) && value >= lower && value <= upper;
		if (!TryNumber(Value, out var number)) return false;
		return Type switch
		{
			"equals" => value == number,
			"greaterThan" => value > number,
			"lessThan" => value < number,
			_ => false
		};
	}

	internal string? TextValue => Value.ValueKind == JsonValueKind.String ? Value.GetString()?.Trim() : null;

	private static bool TryNumber(JsonElement json, out decimal number) =>
		decimal.TryParse(json.ToString(), NumberStyles.Number, CultureInfo.InvariantCulture, out number);
}
