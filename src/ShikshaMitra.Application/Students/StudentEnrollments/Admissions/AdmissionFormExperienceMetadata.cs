using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Volo.Abp;
using Volo.Abp.Data;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

internal sealed class AdmissionFormExperienceMetadata
{
	public AdmissionFormPrintSettingsDto PrintSettings { get; set; } = new();
	public int? CoreFieldPolicyVersion { get; set; }
	public Dictionary<string, bool?> TemplateParentAttestations { get; set; } = new(StringComparer.OrdinalIgnoreCase);
	public string DefaultLanguage { get; set; } = "en";
	public List<string> SupportedLanguages { get; set; } = ["en"];
	public Dictionary<string, AdmissionFormSectionExperienceMetadata> Sections { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

internal sealed class AdmissionFormSectionExperienceMetadata
{
	public bool IsRepeatable { get; set; }
	public int MinEntries { get; set; } = 1;
	public int MaxEntries { get; set; } = 1;
	public string? EntryLabel { get; set; }
	public Dictionary<string, AdmissionFormTranslationDto> Translations { get; set; } = new(StringComparer.OrdinalIgnoreCase);
	public Dictionary<string, Dictionary<string, AdmissionFormTranslationDto>> Fields { get; set; } = new(StringComparer.OrdinalIgnoreCase);
	public Dictionary<string, Dictionary<Guid, string>> InquirySectionPlacements { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

internal static class AdmissionFormMetadataStore
{
	private const string ExperienceKey = "AdmissionFormExperience";
	private const string AuditKey = "AdmissionFormAudit";
	private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

	public static AdmissionFormExperienceMetadata ReadExperience(AdmissionFormDefinition form)
	{
		var metadata = Deserialize(form.GetProperty<string>(ExperienceKey), new AdmissionFormExperienceMetadata());
		metadata.PrintSettings = NormalizePrintSettings(metadata.PrintSettings);
		return metadata;
	}

	internal static AdmissionFormPrintSettingsDto NormalizePrintSettings(AdmissionFormPrintSettingsDto? settings,
		AdmissionFormPrintSettingsDto? saved = null)
	{
		settings ??= saved ?? new();
		var advanced = JsonSerializer.Deserialize<AdmissionFormPrintAdvancedSettingsDto>(
			JsonSerializer.Serialize(settings.Advanced ?? saved?.Advanced, JsonOptions), JsonOptions);
		if (advanced?.Content?.Translations is { } translations)
		{
			foreach (var translation in translations.Values)
			{
				if (translation?.InstructionsHtml is { } html)
					translation.InstructionsHtml = AdmissionFormPrintSettingsValidation.SanitizeInstructionsHtml(html);
			}
		}
		return new()
		{
			Template = settings.Template ?? saved?.Template ?? "simple",
			Layout = settings.Layout,
			PaperSize = settings.PaperSize,
			ShowSchoolHeader = settings.ShowSchoolHeader,
			ShowPhoto = settings.ShowPhoto,
			ShowSignature = settings.ShowSignature,
			Advanced = advanced
		};
	}

	internal static void ValidatePrintSettings(AdmissionFormPrintSettingsDto? settings)
	{
		if (settings == null) return;
		if (settings.Layout is not ("compact" or "spacious") || settings.PaperSize is not ("A4" or "A5" or "LETTER" or "LEGAL") ||
			settings.Template is not (null or "simple" or "boxed-grid" or "structured-classic"))
			throw new UserFriendlyException("Choose a supported print template, compact or spacious layout, and paper size.",
				code: AdmissionFormErrorCodes.InvalidDefinition);
		AdmissionFormPrintSettingsValidation.Validate(settings.Advanced);
	}

	public static void WriteExperience(AdmissionFormDefinition form, CreateUpdateAdmissionFormDto input,
		bool copyingDefinition = false, IEnumerable<string>? legacyFieldCodes = null)
	{
		ValidatePrintSettings(input.PrintSettings);
		var previous = ReadExperience(form);
		var printSettings = NormalizePrintSettings(input.PrintSettings, previous.PrintSettings);
		var identities = AdmissionFormInheritanceMetadataStore.Write(form, input);
		NormalizeInquirySectionPlacements(input);
		var oldCodes = previous.Sections.Values.SelectMany(s => s.Fields.Keys).Concat(legacyFieldCodes ?? [])
			.ToHashSet(StringComparer.OrdinalIgnoreCase);
		var origins = new Dictionary<string, bool?>(StringComparer.OrdinalIgnoreCase);
		foreach (var field in input.Sections.SelectMany(s => s.Fields).Where(f => f.BindingType == AdmissionFormBindingType.Custom))
		{
			var code = field.Code.Trim().ToUpperInvariant();
			var identity = identities[code];
			// Keep prior authorship by semantic identity. Historical versions have no origin marker.
			origins[identity] = previous.TemplateParentAttestations.TryGetValue(identity, out var saved) ? saved :
				field.TemplateParentAttestation ?? (copyingDefinition || oldCodes.Contains(code) ? null : false);
		}
		var languages = input.SupportedLanguages
			.Where(language => !string.IsNullOrWhiteSpace(language))
			.Select(language => language.Trim().ToLowerInvariant())
			.Distinct(StringComparer.OrdinalIgnoreCase)
			.ToList();
		var defaultLanguage = string.IsNullOrWhiteSpace(input.DefaultLanguage)
			? "en"
			: input.DefaultLanguage.Trim().ToLowerInvariant();
		if (!languages.Contains(defaultLanguage, StringComparer.OrdinalIgnoreCase)) languages.Insert(0, defaultLanguage);
		if (languages.Count == 0) languages.Add("en");

		var metadata = new AdmissionFormExperienceMetadata
		{
			PrintSettings = printSettings,
			CoreFieldPolicyVersion = input.CoreFieldPolicyVersion,
			TemplateParentAttestations = origins,
			DefaultLanguage = defaultLanguage,
			SupportedLanguages = languages,
			Sections = input.Sections
				.GroupBy(section => section.Code.Trim().ToUpperInvariant(), StringComparer.OrdinalIgnoreCase)
				.ToDictionary(
				group => group.Key,
				group =>
				{
					var section = group.Last();
					return new AdmissionFormSectionExperienceMetadata
					{
					IsRepeatable = section.IsRepeatable,
					MinEntries = section.IsRepeatable ? Math.Max(0, section.MinEntries) : 1,
					MaxEntries = section.IsRepeatable ? Math.Max(section.MinEntries, section.MaxEntries) : 1,
					EntryLabel = string.IsNullOrWhiteSpace(section.EntryLabel) ? null : section.EntryLabel.Trim(),
					Translations = NormalizeTranslations(section.Translations, languages),
					Fields = section.Fields
						.GroupBy(field => field.Code.Trim().ToUpperInvariant(), StringComparer.OrdinalIgnoreCase)
						.ToDictionary(
						group => group.Key,
						group => NormalizeTranslations(group.Last().Translations, languages),
						StringComparer.OrdinalIgnoreCase),
					InquirySectionPlacements = section.Fields
						.GroupBy(field => field.Code.Trim().ToUpperInvariant(), StringComparer.OrdinalIgnoreCase)
						.Where(group => group.Last().InquirySectionPlacements != null)
						.ToDictionary(group => group.Key, group => group.Last().InquirySectionPlacements!, StringComparer.OrdinalIgnoreCase)
					};
				},
				StringComparer.OrdinalIgnoreCase)
		};
		form.SetProperty(ExperienceKey, JsonSerializer.Serialize(metadata, JsonOptions));
	}

	internal static void NormalizeInquirySectionPlacements(CreateUpdateAdmissionFormDto input)
	{
		var approved = input.Inheritance?.Sources?.Select(source => source.InquiryFormDefinitionId).ToHashSet() ?? [];
		foreach (var field in input.Sections.SelectMany(section => section.Fields))
		{
			if (field.InquirySectionPlacements is not { Count: > 0 } placements)
			{
				field.InquirySectionPlacements = null;
				continue;
			}
			if (input.Purpose != AdmissionFormPurpose.Registration ||
				placements.Any(pair => !approved.Contains(pair.Key) || string.IsNullOrWhiteSpace(pair.Value) || pair.Value.Length > 128))
				throw new UserFriendlyException("Choose a section from an approved Inquiry version for this Registration field.",
					code: AdmissionFormInheritanceErrorCodes.InvalidPolicy);
			field.InquirySectionPlacements = placements.ToDictionary(pair => pair.Key, pair => pair.Value.Trim());
		}
	}

	public static void CopyExperience(AdmissionFormDefinition source, AdmissionFormDefinition target)
	{
		AdmissionFormInheritanceMetadataStore.Copy(source, target);
		var json = source.GetProperty<string>(ExperienceKey);
		if (!string.IsNullOrWhiteSpace(json)) target.SetProperty(ExperienceKey, json);
	}

	internal static void RepairDraftGenderTranslations(AdmissionFormDefinition form, ISet<string> repairedCodes)
	{
		var metadata = ReadExperience(form);
		foreach (var section in metadata.Sections.Values)
			foreach (var field in section.Fields.Where(field => repairedCodes.Contains(field.Key)))
				AdmissionGenderChoices.NormalizeTranslations(field.Value);
		form.SetProperty(ExperienceKey, JsonSerializer.Serialize(metadata, JsonOptions));
	}

	public static List<AdmissionFormAuditEntryDto> ReadAudit(AdmissionFormDefinition form) =>
		Deserialize(form.GetProperty<string>(AuditKey), new List<AdmissionFormAuditEntryDto>());

	public static void AddAudit(AdmissionFormDefinition form, string action, Guid? actorId, string? comment = null)
	{
		var audit = ReadAudit(form);
		audit.Add(new AdmissionFormAuditEntryDto
		{
			Id = Guid.NewGuid(),
			Action = action,
			ActorId = actorId,
			OccurredAt = DateTime.UtcNow,
			Comment = string.IsNullOrWhiteSpace(comment) ? null : comment.Trim(),
			Version = form.Version
		});
		form.SetProperty(AuditKey, JsonSerializer.Serialize(audit.TakeLast(100), JsonOptions));
	}

	private static Dictionary<string, AdmissionFormTranslationDto> NormalizeTranslations(
		Dictionary<string, AdmissionFormTranslationDto>? translations,
		IReadOnlyCollection<string> languages) =>
		(translations ?? new Dictionary<string, AdmissionFormTranslationDto>())
			.Where(item => languages.Contains(item.Key, StringComparer.OrdinalIgnoreCase))
			.ToDictionary(item => item.Key.Trim().ToLowerInvariant(), item => item.Value, StringComparer.OrdinalIgnoreCase);

	private static T Deserialize<T>(string? json, T fallback)
	{
		if (string.IsNullOrWhiteSpace(json)) return fallback;
		try { return JsonSerializer.Deserialize<T>(json, JsonOptions) ?? fallback; }
		catch (JsonException) { return fallback; }
	}
}
