using System;
using System.Collections.Generic;
using System.Linq;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

internal static class AdmissionCoreFieldTranslations
{
	private sealed record Copy(string Label, string? ValidationMessage = null, IReadOnlyDictionary<string, string>? Choices = null);
	private sealed record Languages(Copy Gujarati, Copy Hindi);

	private static readonly Dictionary<string, Languages> CopyByBinding = new(StringComparer.OrdinalIgnoreCase)
	{
		["Applicant.FirstName"] = new(new("પ્રથમ નામ", "પ્રથમ નામ દાખલ કરો."), new("प्रथम नाम", "प्रथम नाम दर्ज करें।")),
		["Applicant.LastName"] = new(new("અટક"), new("अंतिम नाम")),
		["Guardian.FirstName"] = new(new("માતા-પિતાનું નામ", "માતા-પિતાનું નામ દાખલ કરો."), new("माता-पिता का नाम", "माता-पिता का नाम दर्ज करें।")),
		["Guardian.Mobile"] = new(new("માતા-પિતાનો સંપર્ક નંબર", "માન્ય સંપર્ક નંબર દાખલ કરો."), new("माता-पिता का संपर्क नंबर", "मान्य संपर्क नंबर दर्ज करें।")),
		["Guardian.Email"] = new(new("માતા-પિતાનું ઇમેઇલ", "માન્ય ઇમેઇલ સરનામું દાખલ કરો."), new("माता-पिता का ईमेल", "मान्य ईमेल पता दर्ज करें।")),
		["Inquiry.ParentRelationship"] = new(
			new("વિદ્યાર્થી સાથેનો સંબંધ", "વિદ્યાર્થી સાથેનો સંબંધ પસંદ કરો.", new Dictionary<string, string> { ["father"] = "પિતા", ["mother"] = "માતા", ["guardian"] = "વાલી" }),
			new("विद्यार्थी से संबंध", "विद्यार्थी से संबंध चुनें।", new Dictionary<string, string> { ["father"] = "पिता", ["mother"] = "माता", ["guardian"] = "अभिभावक" })),
		["Applicant.DateOfBirth"] = new(new("જન્મ તારીખ", "માન્ય જન્મ તારીખ દાખલ કરો."), new("जन्म तिथि", "मान्य जन्म तिथि दर्ज करें।")),
		["Applicant.Gender"] = new(
			new("લિંગ", "લિંગ પસંદ કરો.", new Dictionary<string, string> { ["Male"] = "પુરુષ", ["Female"] = "સ્ત્રી", ["Other"] = "અન્ય" }),
			new("लिंग", "लिंग चुनें।", new Dictionary<string, string> { ["Male"] = "पुरुष", ["Female"] = "महिला", ["Other"] = "अन्य" }))
	};

	internal static void FillMissing(CreateUpdateAdmissionFormFieldDto field)
	{
		if (field.BindingKey == null || !CopyByBinding.TryGetValue(field.BindingKey, out var defaults)) return;
		field.Translations ??= new(StringComparer.OrdinalIgnoreCase);
		MergeLocale(field.Translations, "gu", defaults.Gujarati);
		MergeLocale(field.Translations, "hi", defaults.Hindi);
	}

	private static void MergeLocale(Dictionary<string, AdmissionFormTranslationDto> translations, string language, Copy defaults)
	{
		var key = translations.Keys.FirstOrDefault(item => string.Equals(item, language, StringComparison.OrdinalIgnoreCase)) ?? language;
		if (!translations.TryGetValue(key, out var locale) || locale == null)
			translations[key] = locale = new();
		locale.Label ??= defaults.Label;
		locale.ValidationMessage ??= defaults.ValidationMessage;
		if (defaults.Choices == null) return;
		locale.Choices ??= new(StringComparer.OrdinalIgnoreCase);
		foreach (var choice in defaults.Choices)
			if (!locale.Choices.Keys.Contains(choice.Key, StringComparer.OrdinalIgnoreCase))
				locale.Choices.Add(choice.Key, choice.Value);
	}
}
