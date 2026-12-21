using System;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ShikshaMitra.HR.Employees;

public sealed class EmployeeCalendarDateJsonConverter : JsonConverter<DateTime>
{
	public override DateTime Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
		ReadCalendarDate(ref reader);

	public override void Write(Utf8JsonWriter writer, DateTime value, JsonSerializerOptions options) =>
		writer.WriteStringValue(value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));

	internal static DateTime ReadCalendarDate(ref Utf8JsonReader reader)
	{
		if (reader.TokenType == JsonTokenType.String)
		{
			if (DateTime.TryParseExact(reader.GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture,
				    DateTimeStyles.None, out var date))
			{
				return date;
			}

			// Older clients send ISO timestamps with an offset. The written date is the intended calendar date.
			if (reader.TryGetDateTimeOffset(out var timestamp))
			{
				return timestamp.Date;
			}
		}

		throw new JsonException("Expected an ISO calendar date.");
	}
}

public sealed class EmployeeNullableCalendarDateJsonConverter : JsonConverter<DateTime?>
{
	public override DateTime? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
		reader.TokenType == JsonTokenType.Null ? null : EmployeeCalendarDateJsonConverter.ReadCalendarDate(ref reader);

	public override void Write(Utf8JsonWriter writer, DateTime? value, JsonSerializerOptions options)
	{
		if (value.HasValue)
		{
			writer.WriteStringValue(value.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
		}
		else
		{
			writer.WriteNullValue();
		}
	}
}
