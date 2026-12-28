using System;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using ShikshaMitra.Students.Compliance;

namespace ShikshaMitra.Students.Records;

internal static class StudentRecordSensitiveJson
{
	internal static JsonElement Mask(string json)
	{
		var node = JsonNode.Parse(json);
		Redact(node);
		return JsonSerializer.SerializeToElement(node);
	}

	internal static void Redact(JsonNode? node)
	{
		if (node is JsonArray array)
		{
			foreach (var value in array) Redact(value);
		}
		else if (node is JsonObject obj)
		{
			foreach (var property in obj.ToArray())
			{
				if (property.Value is JsonValue value && IsIdentifier(property.Key))
				{
					var raw = value.ToString();
					obj[property.Key] = StudentSensitiveValue.IsMasked(raw) || (raw.Length == 14 && raw.StartsWith("XXXX-XXXX-", StringComparison.OrdinalIgnoreCase) && raw[^4..].All(char.IsDigit)) ? raw : StudentSensitiveValue.Mask(raw);
				}
				else Redact(property.Value);
			}
		}
	}

	internal static bool HasMasked(JsonNode? node) => node is JsonObject obj && obj.Any(property =>
		IsIdentifier(property.Key) && property.Value is JsonValue value && StudentSensitiveValue.IsMasked(value.ToString()) ||
		HasMasked(property.Value)) || node is JsonArray array && array.Any(HasMasked);

	internal static void RestoreMasked(JsonNode? node, JsonNode? original)
	{
		if (node is not JsonObject obj) return;
		foreach (var property in obj.ToArray())
		{
			var current = (original as JsonObject)?[property.Key];
			if (IsIdentifier(property.Key) && property.Value is JsonValue value && StudentSensitiveValue.IsMasked(value.ToString()))
				obj[property.Key] = StudentSensitiveValue.PreserveMasked(value.ToString(), current?.ToString());
			else RestoreMasked(property.Value, current);
		}
	}

	internal static bool IsIdentifier(string name)
	{
		var normalized = new string(name.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
		return Identifiers.Any(identifier => normalized.EndsWith(identifier, StringComparison.OrdinalIgnoreCase));
	}

	internal static JsonElement MaskIdentifier(JsonElement value)
	{
		if (value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) return value;
		if (value.ValueKind == JsonValueKind.Array)
			return JsonSerializer.SerializeToElement(value.EnumerateArray().Select(MaskIdentifier).ToList());
		var raw = value.ToString();
		if (raw == "Restricted" || StudentSensitiveValue.IsMasked(raw) ||
			(raw.Length == 14 && raw.StartsWith("XXXX-XXXX-", StringComparison.OrdinalIgnoreCase) && raw[^4..].All(char.IsDigit)))
			return value;
		return JsonSerializer.SerializeToElement(StudentSensitiveValue.Mask(raw));
	}


	private static readonly string[] Identifiers =
		["adharNo", "aadharNo", "aadhaarNo", "aadhaarNumber", "panNo", "panNumber", "accountNo", "accountNumber"];
}
