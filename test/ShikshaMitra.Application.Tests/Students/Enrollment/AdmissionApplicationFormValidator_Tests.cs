using System;
using System.Collections.Generic;
using Shouldly;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using Xunit;

namespace ShikshaMitra.Students;

public class AdmissionApplicationFormValidator_Tests
{
	[Fact]
	public void Date_restriction_uses_current_day()
	{
		var field = new AdmissionFormFieldDefinition(Guid.NewGuid(), Guid.NewGuid(), SectionId, "PAST_DATE", "Past date",
			AdmissionFormFieldType.Date, AdmissionFormBindingType.Custom, null, false, false, 0, null, null, null,
			"{\"disableFuture\":true}", null);
		var validator = new AdmissionApplicationFormValidator(new AdmissionWorkflowConditionEvaluator());

		validator.Validate([field], [Section(SectionId)], new Dictionary<string, string>
		{
			[field.Code] = DateTime.UtcNow.ToString("yyyy-MM-dd")
		}).Errors.ShouldBeEmpty();
		validator.Validate([field], [Section(SectionId)], new Dictionary<string, string>
		{
			[field.Code] = DateTime.UtcNow.AddDays(1).ToString("yyyy-MM-dd")
		}).FieldErrors.ShouldContainKey(field.Code);
	}

	[Theory]
	[InlineData("Applicant.LastName")]
	[InlineData("Applicant.MiddleName")]
	public void Single_name_students_do_not_require_optional_name_parts_in_legacy_forms(string binding)
	{
		var field = new AdmissionFormFieldDefinition(Guid.NewGuid(), Guid.NewGuid(), SectionId, "NAME_PART", "Name part",
			AdmissionFormFieldType.Text, AdmissionFormBindingType.System, binding, true, false, 0, null, null, null, null, null);
		var validator = new AdmissionApplicationFormValidator(new AdmissionWorkflowConditionEvaluator());
		validator.Validate([field], [Section(SectionId)], new Dictionary<string, string>()).Errors.ShouldBeEmpty();
	}

	[Fact]
	public void Optional_field_without_required_rule_does_not_become_required()
	{
		var validator = new AdmissionApplicationFormValidator(new AdmissionWorkflowConditionEvaluator());
		var field = Field("OPTIONAL_FIELD", required: false);

		var result = validator.Validate([field], [Section(field.SectionId)], new Dictionary<string, string>());

		result.Errors.ShouldBeEmpty();
	}

	[Fact]
	public void Required_rule_is_applied_only_when_condition_matches()
	{
		var validator = new AdmissionApplicationFormValidator(new AdmissionWorkflowConditionEvaluator());
		var field = Field("PREVIOUS_SCHOOL", required: false, requiredRuleJson: "{\"field\":\"HAS_PREVIOUS_SCHOOL\",\"operator\":\"Equals\",\"value\":true}");

		validator.Validate([field], [Section(field.SectionId)], new Dictionary<string, string> { ["HAS_PREVIOUS_SCHOOL"] = "false" }).Errors.ShouldBeEmpty();
		validator.Validate([field], [Section(field.SectionId)], new Dictionary<string, string> { ["HAS_PREVIOUS_SCHOOL"] = "true" }).FieldErrors.ShouldContainKey("PREVIOUS_SCHOOL");
	}

	[Theory]
	[InlineData(AdmissionFormFieldType.MultiSelect, "[]", "[\"BUS\"]")]
	[InlineData(AdmissionFormFieldType.MultiSelect, "[\"\",null]", "[\"BUS\"]")]
	[InlineData(AdmissionFormFieldType.AddressGroup, "{}", "{\"city\":\"Surat\"}")]
	[InlineData(AdmissionFormFieldType.AddressGroup, "{\"addressLine1\":\"\",\"addressLine2\":\"\",\"city\":\" \",\"state\":null,\"country\":\"\",\"postalCode\":\"\"}", "{\"city\":\"Surat\"}")]
	public void Clearing_a_required_structured_answer_requires_the_parent_to_enter_an_answer_again(
		AdmissionFormFieldType type, string empty, string answered)
	{
		var validator = new AdmissionApplicationFormValidator(new AdmissionWorkflowConditionEvaluator());
		var field = StructuredField(type, required: true);
		var optional = StructuredField(type, required: false);
		var values = new Dictionary<string, string> { [field.Code] = empty };

		validator.Validate([field], [Section(field.SectionId)], values).FieldErrors[field.Code].ShouldContain("is required");
		validator.Validate([optional], [Section(optional.SectionId)], values).Errors.ShouldBeEmpty();
		values[field.Code] = answered;
		validator.Validate([field], [Section(field.SectionId)], values).Errors.ShouldBeEmpty();
	}

	[Theory]
	[InlineData(AdmissionFormFieldType.MultiSelect, "{\"value\":\"BUS\"}")]
	[InlineData(AdmissionFormFieldType.MultiSelect, "[\"BUS\",\"INVALID\"]")]
	[InlineData(AdmissionFormFieldType.AddressGroup, "[]")]
	public void Malformed_nonempty_structured_answers_still_fail_validation(AdmissionFormFieldType type, string invalid)
	{
		var validator = new AdmissionApplicationFormValidator(new AdmissionWorkflowConditionEvaluator());
		var field = StructuredField(type, required: false);
		validator.Validate([field], [Section(field.SectionId)], new Dictionary<string, string>
		{
			[field.Code] = invalid
		}).FieldErrors.ShouldContainKey(field.Code);
	}

	[Fact]
	public void Repeatable_section_validates_each_entry_and_configured_range()
	{
		var validator = new AdmissionApplicationFormValidator(new AdmissionWorkflowConditionEvaluator());
		var field = Field("SIBLING_NAME", required: true);
		var section = Section(field.SectionId);
		var experience = new AdmissionFormExperienceMetadata
		{
			Sections = new Dictionary<string, AdmissionFormSectionExperienceMetadata>(StringComparer.OrdinalIgnoreCase)
			{
				[section.Code] = new() { IsRepeatable = true, MinEntries = 2, MaxEntries = 3 }
			}
		};

		var missing = validator.Validate([field], [section], new Dictionary<string, string>
		{
			[field.Code] = "[\"Aarav\",\"\"]"
		}, experience);
		missing.FieldErrors.ShouldContainKey("SIBLING_NAME[1]");

		var valid = validator.Validate([field], [section], new Dictionary<string, string>
		{
			[field.Code] = "[\"Aarav\",\"Diya\"]"
		}, experience);
		valid.Errors.ShouldBeEmpty();
	}

	[Theory]
	[InlineData("false", "[]", false)]
	[InlineData("false", "[\"\",\"\",\"\",\"\"]", false)]
	[InlineData("true", "[]", true)]
	[InlineData("true", "[\"Aarav\"]", false)]
	public void Hidden_repeatable_sections_do_not_validate_minimum_maximum_or_child_answers(string hasSibling, string entries, bool invalid)
	{
		var validator = new AdmissionApplicationFormValidator(new AdmissionWorkflowConditionEvaluator());
		var field = Field("SIBLING_NAME", required: true);
		var section = new AdmissionFormSectionDefinition(field.SectionId, Guid.NewGuid(), "SIBLINGS", "Siblings", 0,
			"{\"field\":\"HAS_SIBLING\",\"operator\":\"Equals\",\"value\":true}");
		var experience = new AdmissionFormExperienceMetadata
		{
			Sections = new(StringComparer.OrdinalIgnoreCase) { [section.Code] = new() { IsRepeatable = true, MinEntries = 1, MaxEntries = 3 } }
		};
		var result = validator.Validate([field], [section], new Dictionary<string, string>
		{
			["HAS_SIBLING"] = hasSibling, [field.Code] = entries
		}, experience);

		if (invalid) result.FieldErrors.ShouldContainKey(section.Code);
		else result.Errors.ShouldBeEmpty();
	}

	[Fact]
	public void A_repeatable_section_hidden_by_its_global_rule_cannot_be_made_visible_by_an_individual_row()
	{
		var definition = new AdmissionFormDto
		{
			Id = Guid.NewGuid(),
			Sections =
			[
				new()
				{
					Id = SectionId, Code = "SIBLINGS", Name = "Siblings", IsRepeatable = true, MinEntries = 1, MaxEntries = 3,
					VisibilityRuleJson = "{\"field\":\"SHOW\",\"operator\":\"Equals\",\"value\":\"Yes\"}",
					Fields = [new() { Id = Guid.NewGuid(), SectionId = SectionId, Code = "SHOW", Label = "Show", FieldType = AdmissionFormFieldType.Text,
						BindingType = AdmissionFormBindingType.Custom, BindingKey = "SHOW", Required = true }]
				}
			]
		};
		var validator = new AdmissionApplicationFormValidator(new AdmissionWorkflowConditionEvaluator());
		var values = new Dictionary<string, string> { ["SHOW"] = "[\"Yes\"]" };
		AdmissionEffectiveFormResolver.VisibleFieldCodes(definition, values, validator).ShouldBeEmpty();
		validator.Validate(AdmissionEffectiveFormResolver.MaterializeFields(definition),
			AdmissionEffectiveFormResolver.MaterializeSections(definition), values, AdmissionEffectiveFormResolver.Experience(definition)).Errors.ShouldBeEmpty();
	}

	[Theory]
	[InlineData("[]")]
	[InlineData("{\"field\":123,\"operator\":\"Equals\",\"value\":\"Yes\"}")]
	[InlineData("{\"operator\":\"Equals\",\"value\":\"Yes\"}")]
	public void Malformed_historical_visibility_rules_do_not_crash_application_validation(string rule)
	{
		var validator = new AdmissionApplicationFormValidator(new AdmissionWorkflowConditionEvaluator());
		var field = new AdmissionFormFieldDefinition(Guid.NewGuid(), Guid.NewGuid(), SectionId, "QUESTION", "Question",
			AdmissionFormFieldType.Text, AdmissionFormBindingType.Custom, "QUESTION", true, false, 0, null, null, null, null, rule);

		validator.Validate([field], [Section(SectionId)], new Dictionary<string, string>()).Errors.ShouldBeEmpty();
		validator.GetVisibleFieldCodes([field], [Section(SectionId)], new Dictionary<string, string>()).ShouldBeEmpty();
	}

	[Theory]
	[InlineData("", false)]
	[InlineData(" ", false)]
	[InlineData("0", true)]
	[InlineData("17", true)]
	[InlineData("18", false)]
	[InlineData("unknown", false)]
	public void Numeric_visibility_distinguishes_missing_answers_from_zero(string age, bool visible)
	{
		var validator = new AdmissionApplicationFormValidator(new AdmissionWorkflowConditionEvaluator());
		var field = new AdmissionFormFieldDefinition(Guid.NewGuid(), Guid.NewGuid(), SectionId, "GUARDIAN", "Guardian",
			AdmissionFormFieldType.Text, AdmissionFormBindingType.Custom, "GUARDIAN", true, false, 0, null, null, null, null,
			"{\"field\":\"AGE\",\"operator\":\"LessThan\",\"value\":18}");
		var values = new Dictionary<string, string> { ["AGE"] = age };

		validator.GetVisibleFieldCodes([field], [Section(SectionId)], values).Contains(field.Code).ShouldBe(visible);
		validator.Validate([field], [Section(SectionId)], values).FieldErrors.ContainsKey(field.Code).ShouldBe(visible);
	}

	[Fact]
	public void Experience_metadata_round_trips_languages_repetition_and_translations()
	{
		var form = new AdmissionFormDefinition(Guid.NewGuid(), null, "Admission", "ADMISSION", AdmissionFormLayoutType.SinglePage);
		var input = new CreateUpdateAdmissionFormDto
		{
			Name = "Admission",
			Code = "ADMISSION",
			DefaultLanguage = "gu",
			SupportedLanguages = ["en", "gu"],
			Sections =
			[
				new CreateUpdateAdmissionFormSectionDto
				{
					Code = "SIBLINGS", Name = "Siblings", IsRepeatable = true, MinEntries = 0, MaxEntries = 5,
					Translations = new Dictionary<string, AdmissionFormTranslationDto>
					{
						["gu"] = new() { Label = "ભાઈ બહેન" }
					}
				}
			]
		};

		AdmissionFormMetadataStore.WriteExperience(form, input);
		var stored = AdmissionFormMetadataStore.ReadExperience(form);

		stored.DefaultLanguage.ShouldBe("gu");
		stored.SupportedLanguages.ShouldContain("en");
		stored.Sections["SIBLINGS"].IsRepeatable.ShouldBeTrue();
		stored.Sections["SIBLINGS"].MaxEntries.ShouldBe(5);
		stored.Sections["SIBLINGS"].Translations["gu"].Label.ShouldBe("ભાઈ બહેન");
	}

	private static AdmissionFormFieldDefinition Field(string code, bool required, string? requiredRuleJson = null)
	{
		return new AdmissionFormFieldDefinition(Guid.NewGuid(), Guid.NewGuid(), SectionId, code, code,
			AdmissionFormFieldType.Text, AdmissionFormBindingType.Custom, code, required, false, 0,
			null, null, null, null, null, null, requiredRuleJson);
	}

	private static AdmissionFormFieldDefinition StructuredField(AdmissionFormFieldType type, bool required) =>
		new(Guid.NewGuid(), Guid.NewGuid(), SectionId, "QUESTION", "Question", type,
			AdmissionFormBindingType.Custom, "QUESTION", required, false, 0, null, null, null, null, null,
			type == AdmissionFormFieldType.MultiSelect ? "[\"BUS\"]" : null);

	private static Guid SectionId { get; } = Guid.NewGuid();
	private static AdmissionFormSectionDefinition Section(Guid sectionId) => new(sectionId, Guid.NewGuid(), "GENERAL", "General", 0, null);
}
