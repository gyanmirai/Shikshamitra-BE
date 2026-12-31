using System;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ShikshaMitra.TenantSettings.AcademicSetups.EducationBoards;

public sealed class EducationBoardCalendarDateJsonConverter : JsonConverter<DateTime>
{
	public override DateTime Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
		DateTime.SpecifyKind(reader.GetDateTimeOffset().Date, DateTimeKind.Utc);

	public override void Write(Utf8JsonWriter writer, DateTime value, JsonSerializerOptions options) =>
		writer.WriteStringValue(EducationBoardCalendarDate.FromStored(value));
}
