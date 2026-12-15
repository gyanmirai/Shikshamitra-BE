using System;
using System.Collections.Generic;
using System.Linq;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

// Supplemental identity belongs to this registration instance. Never edit the school's published schema.
internal static class AdmissionLegacyIdentityCapture
{
	internal static bool CanCollect(AdmissionFormDto registration, string key)
	{
		if (registration.CoreFieldPolicyVersion.HasValue || key is not ("Applicant.DateOfBirth" or "Applicant.Gender")) return false;
		var matches = registration.Sections.SelectMany(section => section.Fields.Where(field =>
			field.BindingType == AdmissionFormBindingType.System && string.Equals(field.BindingKey, key, StringComparison.OrdinalIgnoreCase))
			.Select(field => (section, field))).ToList();
		if (matches.Count == 0) return true;
		if (matches.Count != 1) return false;
		var (section, field) = matches[0];
		return field.BindingKey == key && !field.ReadOnly && !section.IsRepeatable &&
			string.IsNullOrWhiteSpace(section.VisibilityRuleJson) && string.IsNullOrWhiteSpace(section.StepVisibilityRuleJson) &&
			(!section.StepId.HasValue || !registration.Sections.Any(other => other.StepId == section.StepId && !string.IsNullOrWhiteSpace(other.StepVisibilityRuleJson))) &&
			string.IsNullOrWhiteSpace(field.VisibilityRuleJson) && AdmissionJourneyIdentityConfiguration.CompatibleType(
				new() { FieldType = field.FieldType, OptionsJson = field.OptionsJson }, key);
	}

	internal static bool Prepare(AdmissionFormDto definition, bool needsBirthDate, bool needsGender)
	{
		if (definition.CoreFieldPolicyVersion.HasValue || (!needsBirthDate && !needsGender)) return false;
		var fields = definition.Sections.SelectMany(section => section.Fields).ToList();
		var codes = fields.Select(field => field.Code).ToHashSet(StringComparer.OrdinalIgnoreCase);
		AdmissionFormSectionDto? supplemental = null;
		var changed = false;
		foreach (var key in new[] { "Applicant.DateOfBirth", "Applicant.Gender" })
		{
			var isBirthDate = key == "Applicant.DateOfBirth";
			if (!(isBirthDate ? needsBirthDate : needsGender) || !CanCollect(definition, key)) continue;
			var existing = fields.SingleOrDefault(field => field.BindingType == AdmissionFormBindingType.System && field.BindingKey == key);
			if (existing != null)
			{
				changed |= !existing.Required;
				existing.Required = true;
				continue;
			}
			if (supplemental == null)
			{
				var sectionId = Guid.NewGuid();
				var sectionCode = UniqueCode("REGISTRATION_IDENTITY", definition.Sections.Select(section => section.Code).ToHashSet(StringComparer.OrdinalIgnoreCase));
				supplemental = new() { Id = sectionId, FormDefinitionId = definition.Id, Name = "Required student details", Code = sectionCode,
					DisplayOrder = definition.Sections.Select(section => section.DisplayOrder).DefaultIfEmpty(-1).Max() + 1 };
				if (definition.LayoutType == AdmissionFormLayoutType.Stepper)
				{
					supplemental.StepId = sectionId;
					supplemental.StepName = supplemental.Name;
					supplemental.StepCode = UniqueCode(sectionCode, definition.Sections.Select(section => section.StepCode ?? section.Code).ToHashSet(StringComparer.OrdinalIgnoreCase));
					supplemental.StepDisplayOrder = definition.Sections.Select(section => section.StepDisplayOrder ?? section.DisplayOrder).DefaultIfEmpty(-1).Max() + 1;
				}
				definition.Sections.Add(supplemental);
			}
			supplemental.Fields.Add(new()
			{
				Id = Guid.NewGuid(), FormDefinitionId = definition.Id, SectionId = supplemental.Id, BindingKey = key,
				FieldIdentity = "system:" + key.ToUpperInvariant(), BindingType = AdmissionFormBindingType.System,
				Code = UniqueCode(isBirthDate ? "IDENTITY_DATE_OF_BIRTH" : "IDENTITY_GENDER", codes), Required = true,
				Label = isBirthDate ? "Date of birth" : "Gender", FieldType = isBirthDate ? AdmissionFormFieldType.Date : AdmissionFormFieldType.Select,
				OptionsJson = isBirthDate ? null : AdmissionCoreFieldPolicy.GenderOptions, DisplayOrder = supplemental.Fields.Count
			});
			changed = true;
		}
		definition.SectionCount = definition.Sections.Count;
		return changed;
	}

	private static string UniqueCode(string prefix, HashSet<string> used)
	{
		var code = prefix;
		for (var index = 2; !used.Add(code); index++) code = prefix + "_" + index;
		return code;
	}
}
