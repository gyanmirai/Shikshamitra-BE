using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using ShikshaMitra.Students.StudentEnrollments.Admissions;

namespace ShikshaMitra.Students.Records;

internal static class StudentRecordOfferingLayout
{
	// Use the same identity dimensions for lookup and migration. Labels, display order and generated child IDs change between versions.
	internal static string Question(AdmissionFormSectionDto section, AdmissionFormFieldDto field)
	{
		var identity = field.InheritedFrom?.FieldIdentity ?? field.FieldIdentity ??
			(field.BindingType == AdmissionFormBindingType.System ? field.BindingKey : field.Code);
		var options = AdmissionAcademicFormOptions.OptionsJson(field.Code, field.FieldType, field.OptionsJson);
		AdmissionFormMasterDataValidator.TrySource(options, out var catalogue, out _);
		return $"{field.BindingType}:{identity}:{field.FieldType}:{section.IsRepeatable}:{catalogue}".ToUpperInvariant();
	}

	public static void Apply(StudentRecordRegistrationSourceDto source)
	{
		var original = source.Definition!;
		var current = source.OfferingLayout!;
		var previousFields = original.Sections.SelectMany(section => section.Fields.Select(field =>
			(Key: Question(section, field), Field: field, StorageKey: StudentRecordCustomDetailsService.Identity(source, field)))).ToLookup(item => item.Key);
		var retained = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		var originals = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
		foreach (var section in current.Sections)
			foreach (var field in section.Fields)
			{
				var key = Question(section, field);
				var matches = previousFields[key].ToList();
				if (matches.Count == 1)
				{
					var old = matches[0].Field;
					retained.Add(old.Code);
					source.ProfileStorageKeys[field.Code] = matches[0].StorageKey;
					if (source.OriginalValues.TryGetValue(old.Code, out var value)) originals[field.Code] = value;
				}
				else source.ProfileStorageKeys[field.Code] = $"{source.FormFamilyId:D}:PROFILE:{key}";
				if (IsParentAttestation(field))
				{
					field.ReadOnly = true;
					if (!originals.TryGetValue(field.Code, out var collected) || !StudentRecordCustomDetailsService.HasValue(collected))
						source.NotCollectedFieldCodes.Add(field.Code);
				}
				// Admission defaults are suggestions to a new applicant, never evidence about an admitted student.
				field.DefaultValue = null;
			}
		foreach (var item in previousFields.SelectMany(group => group))
		{
			var field = item.Field;
			if (source.FormMaskedFieldCodes.Contains(field.Code)) continue;
			if (retained.Contains(field.Code)) continue;
			if (source.CurrentValues.TryGetValue(field.Code, out var value) && StudentRecordCustomDetailsService.HasValue(value))
				source.PreviousDetails.Add(new(field.Label, value, field.OptionsJson));
			else if (source.OriginalValues.TryGetValue(field.Code, out value) && StudentRecordCustomDetailsService.HasValue(value))
				source.PreviousDetails.Add(new(field.Label, value, field.OptionsJson));
		}
		source.Definition = current;
		source.OriginalValues = originals;
	}

	internal static void CaptureSubmission(StudentRecordRegistrationSourceDto source)
	{
		foreach (var field in StudentRecordFormProjection.Fields(source))
			if (!source.FormMaskedFieldCodes.Contains(field.Code) && source.OriginalValues.TryGetValue(field.Code, out var value) &&
				StudentRecordCustomDetailsService.HasValue(value))
				source.SubmittedDetails.Add(new(field.Label, value, field.OptionsJson));
	}

	// Older templates have no stored origin. Compare the exact authored binding and type, including before inheritance remapping.
	internal static bool IsParentAttestation(AdmissionFormFieldDto field)
	{
		if (field.BindingType != AdmissionFormBindingType.Custom) return false;
		if (field.TemplateParentAttestation.HasValue) return field.TemplateParentAttestation.Value;
		var code = field.InheritedFrom?.SourceFieldCode ?? field.Code;
		var bindingKey = field.InheritedFrom?.SourceBindingKey ?? field.BindingKey;
		if (bindingKey != code) return false;
		return (field.FieldType, code) switch
		{
			(AdmissionFormFieldType.Checkbox, "DECLARATION_ACCEPTED" or "EMERGENCY_TREATMENT_CONSENT") => true,
			(AdmissionFormFieldType.Text, "DECLARATION_NAME" or "CONSENT_GUARDIAN_NAME") => true,
			(AdmissionFormFieldType.Select, "PHOTO_CONSENT" or "TRIP_CONSENT" or "EMERGENCY_CARE_CONSENT" or
				"DIGITAL_PLATFORM_CONSENT" or "COMMUNICATION_CONSENT") => true,
			_ => false
		};
	}

	internal record SavedSchema(Guid SubmissionId, AdmissionFormDto? Definition);

	internal static void AlignCurrentKeys(List<StudentRecordRegistrationSourceDto> sources)
	{
		var keys = new Dictionary<(Guid Family, string Question), string>();
		foreach (var source in sources.OrderByDescending(source => source.IsBaseline))
			foreach (var section in source.Definition!.Sections)
				foreach (var field in section.Fields)
				{
					var identity = (source.FormFamilyId, Question(section, field));
					keys.TryAdd(identity, StudentRecordCustomDetailsService.Identity(source, field));
					source.ProfileStorageKeys[field.Code] = keys[identity];
				}
	}

	internal static List<SavedSchema> SavedSchemas(StudentRecordCustomProfile? profile) =>
		profile == null ? [] : JsonSerializer.Deserialize<List<SavedSchema>>(profile.SchemaJson, StudentRecordPayloadService.JsonOptions) ?? [];

	// Preserve values first collected through Details on an intermediate revision, even when neither the submitted form
	// nor the current layout contains that question. Only include questions saved against this admission source.
	internal static void AppendPreviousValues(StudentRecordRegistrationSourceDto source, List<SavedSchema> schemas,
		IReadOnlyDictionary<string, JsonElement> atoms, Func<AdmissionFormFieldDto, bool> canRead)
	{
		var known = source.Definition!.Sections.SelectMany(s => s.Fields.Select(f => Question(s, f))).ToHashSet(StringComparer.Ordinal);
		foreach (var saved in schemas.Where(s => s.SubmissionId == source.SubmissionId && s.Definition != null &&
			s.Definition.Id != source.FormDefinitionId).OrderByDescending(s => s.Definition!.Version))
			foreach (var section in saved.Definition!.Sections)
				foreach (var field in section.Fields)
				{
					var key = Question(section, field);
					if (!known.Add(key) || !canRead(field) || StudentRecordFormProjection.Protected(field) ||
						!StudentRecordCustomDetailsService.CanEditField(field)) continue;
					if (atoms.TryGetValue($"{source.FormFamilyId:D}:PROFILE:{key}", out var value) && StudentRecordCustomDetailsService.HasValue(value))
						source.PreviousDetails.Add(new(field.Label, value, field.OptionsJson));
				}
	}
}
