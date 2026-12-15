using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using ShikshaMitra.Common.IdentityCards;
using Volo.Abp;
using ShikshaMitra.TenantSettings.SchoolIdentity;

namespace ShikshaMitra.Students.Records;

internal static class StudentIdCardDesign
{
	private static readonly string[] LegacyStudentFields = ["StudentName", "GRNumber", "Class", "Division", "AcademicYear", "DateOfBirth"];
	private static readonly string[] StudentFields = [.. LegacyStudentFields, "RollNo"];
	private static readonly string[] Bindings = [.. StudentFields, "CardNumber", "schoolName", "schoolAddress", "headerText", "footerText", "static", "photo"];
	private static readonly JsonSerializerOptions LayoutJsonOptions = new(IdentityCardSchema.JsonOptions) { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

	public static bool HasValidStudentFields(IReadOnlyCollection<string>? fields, int schemaVersion)
	{
		var allowed = schemaVersion == 2 ? StudentFields : LegacyStudentFields;
		return fields is { Count: > 0 } && fields.Count <= allowed.Length &&
			fields.Distinct().Count() == fields.Count && fields.All(field => allowed.Contains(field));
	}

	public static (IdentityCardLayout Layout, IdentityCardPrintSettings Settings) Resolve(StudentIdCardTemplateDto template, bool cardOutput = false)
	{
		try
		{
			var layout = ParseLayout(template);
			var settings = IdentityCardSchema.ParsePrint(template.PrintSettingsJson, schemaVersion: template.SchemaVersion);
			if (cardOutput)
			{
				settings.PageSize = "Card";
				settings.BackOffsetXmm = settings.BackOffsetYmm = 0;
			}
			_ = IdentityCardGeometry.Sheet(layout, settings);
			if (!template.BackSideEnabled && settings.SideMode == "back") throw IdentityCardGeometry.Invalid("Enable the back before selecting back-only output.");
			return (layout, settings);
		}
		catch (BusinessException ex) when (ex.Code == IdentityCardGeometry.InvalidConfiguration)
		{
			throw new BusinessException("Students:Records:InvalidIdTemplate").WithData("detail", ex.Data["detail"] ?? "Invalid identity card configuration.");
		}
	}

	public static IdentityCardLayout ParseLayout(StudentIdCardTemplateDto template) =>
		IdentityCardSchema.ParseLayout(template.LayoutJson ?? "", Bindings, template.SchemaVersion, template.BackSideEnabled, allowSignature: true);

	public static IEnumerable<StudentIdCardTextFitIssueDto> CheckTemplateTextFit(IdentityCardLayout layout, StudentIdCardTemplateDto template)
	{
		foreach (var (side, element) in ActiveText(layout, template))
		{
			var (fits, smallerFontSize) = IdentityCardSvgRenderer.MeasureTextFit(element, TextValue(template, element));
			if (fits) continue;
			var label = ElementName(element);
			yield return new(side, element.Id, label, smallerFontSize,
				$"Text in '{label}' does not fit on the {side}. Enlarge the element or reduce its font size.");
		}
	}

	public static void PrepareAssignmentText(StudentIdCardTemplateDto snapshot, Dictionary<string, string?> studentFields, string? cardNumber)
	{
		if (snapshot.SchemaVersion != 2) return;

		var (layout, _) = Resolve(snapshot);
		var studentName = studentFields.GetValueOrDefault("StudentName");
		var changed = false;
		foreach (var (side, element) in ActiveText(layout, snapshot))
		{
			var value = TextValue(snapshot, element, studentFields, cardNumber);
			if (string.IsNullOrWhiteSpace(value)) continue;
			if (element.FieldKey == "StudentName")
			{
				var (fits, smallerFontSize) = IdentityCardSvgRenderer.MeasureTextFit(element, value);
				if (fits) continue;
				if (smallerFontSize is { } size)
				{
					element.Style.FontSize = size;
					changed = true;
					continue;
				}
			}
			else if (IdentityCardSvgRenderer.TextFits(element, value)) continue;

			var student = element.FieldKey is { } field && (field == "CardNumber" || StudentFields.Contains(field))
				? $" for student '{studentName ?? "Unknown student"}'" : "";
			throw IdentityCardGeometry.Invalid($"Text in '{ElementName(element)}' on the {side}{student} does not fit. Open I-Card Templates to enlarge the element or reduce its font size.");
		}
		if (changed) snapshot.LayoutJson = JsonSerializer.Serialize(layout, LayoutJsonOptions);
	}

	private static IEnumerable<(string Side, IdentityCardLayoutElement Element)> ActiveText(IdentityCardLayout layout, StudentIdCardTemplateDto template)
	{
		foreach (var (side, design) in new[] { ("front", layout.Front), ("back", template.BackSideEnabled ? layout.Back : null) })
			foreach (var element in design?.Elements ?? [])
				if (element.Type == "text" && element.Visible && element.Opacity != 0 && IsEnabledBinding(template, element))
					yield return (side, element);
	}

	private static string ElementName(IdentityCardLayoutElement element) =>
		string.IsNullOrWhiteSpace(element.Label) ? element.Id : element.Label;

	private static bool IsEnabledBinding(StudentIdCardTemplateDto template, IdentityCardLayoutElement element) =>
		element.FieldKey is null or "" or "schoolName" or "schoolAddress" or "headerText" or "footerText" or "static" or "CardNumber" || template.Fields.Contains(element.FieldKey);

	private static string? TextValue(StudentIdCardTemplateDto template, IdentityCardLayoutElement element,
		Dictionary<string, string?>? studentFields = null, string? cardNumber = null) => element.FieldKey switch
	{
		"schoolName" => template.SchoolName,
		"schoolAddress" => template.SchoolAddress,
		"headerText" => template.HeaderText,
		"footerText" => template.FooterText,
		"CardNumber" => cardNumber,
		"static" or null or "" => element.Value,
		_ => studentFields?.GetValueOrDefault(element.FieldKey)
	};

	public static IdentityCardArtwork Artwork(StudentIdCardDto card, byte[]? photo, byte[]? logo,
		byte[]? signature = null, bool forAssignmentPrint = false)
	{
		var template = card.TemplateSnapshot;
		var (layout, _) = Resolve(template);
		var hasCardNumber = !string.IsNullOrWhiteSpace(card.CardNumber) && card.CardNumber != "Preview";
		if (forAssignmentPrint && layout.PresetKey == "classic-identity")
			HideRepeatedClassicYear(layout, template);
		string? Value(IdentityCardLayoutElement element) => TextValue(template, element, card.StudentSnapshot, card.CardNumber);
		bool Enabled(IdentityCardLayoutElement element) => element.Type switch
		{
			"logo" => template.Logo.Mode != SchoolIdentityAssetMode.Hidden && (!forAssignmentPrint || logo is { Length: > 0 }),
			"signature" => signature != null && template.Signature is { Mode: not SchoolIdentityAssetMode.Hidden },
			"qr" => template.ShowQrCode,
			"barcode" => !forAssignmentPrint || hasCardNumber,
			"photo" => template.ShowPhoto && (!forAssignmentPrint || photo is { Length: > 0 }),
			"image" => !forAssignmentPrint || !string.IsNullOrWhiteSpace(element.ImageData),
			"text" when forAssignmentPrint && (string.IsNullOrWhiteSpace(Value(element)) ||
				(element.FieldKey == "CardNumber" && !hasCardNumber)) => false,
			_ => IsEnabledBinding(template, element)
		};
		string Render(bool back) => IdentityCardSvgRenderer.Render(layout, back, Value, Enabled, logo, photo, card.StudentId.ToString("N"), card.CardNumber, signature: signature);
		return new(Render(false), template.BackSideEnabled ? Render(true) : null);
	}

	private static void HideRepeatedClassicYear(IdentityCardLayout layout, StudentIdCardTemplateDto template)
	{
		if (!template.Fields.Contains("AcademicYear")) return;
		var elements = layout.Front.Elements;
		var year = elements.Find(e => e.Id == "additional-record" && e.Visible && e.Type == "text" && e.FieldKey == "AcademicYear");
		var repeat = elements.Find(e => e.Id == "validity" && e.Visible && e.Type == "text" && e.FieldKey == "AcademicYear");
		if (year != null && repeat != null && year.Prefix == repeat.Prefix && year.Label == repeat.Label &&
			year.Style.ShowLabel == repeat.Style.ShowLabel && year.Style.Separator == repeat.Style.Separator)
			repeat.Visible = false;
	}
}
