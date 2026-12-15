using System;
using ShikshaMitra.Students.Records;
using ShikshaMitra.Students.StudentRecords;
using Shouldly;
using Xunit;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public class StudentRecordInheritedIdentity_Tests
{
	[Theory]
	[InlineData("DECLARATION_ACCEPTED", "DECLARATION_ACCEPTED", AdmissionFormFieldType.Checkbox, true)]
	[InlineData("PHOTO_CONSENT", "PHOTO_CONSENT", AdmissionFormFieldType.Select, true)]
	[InlineData("CONSENT_GUARDIAN_NAME", "CONSENT_GUARDIAN_NAME", AdmissionFormFieldType.Text, true)]
	[InlineData("PHOTO_CONSENT", "CUSTOM_PHOTO_POLICY", AdmissionFormFieldType.Select, false)]
	[InlineData("SCHOOL_CONSENT", "SCHOOL_CONSENT", AdmissionFormFieldType.Select, false)]
	[InlineData("DECLARATION_ACCEPTED", "DECLARATION_ACCEPTED", AdmissionFormFieldType.Text, false)]
	public void Profile_attestation_uses_the_template_binding_type_and_code(string code, string binding, AdmissionFormFieldType type, bool expected)
	{
		StudentRecordOfferingLayout.IsParentAttestation(new() { Code = code, BindingKey = binding,
			BindingType = AdmissionFormBindingType.Custom, FieldType = type, Label = "Parent consent" }).ShouldBe(expected);
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	[InlineData(null)]
	public void Profile_attestation_origin_survives_a_version_copy_and_code_change(bool? nativeTemplate)
	{
		var original = new AdmissionFormDefinition(Guid.NewGuid(), Guid.NewGuid(), "Registration", "REG", AdmissionFormLayoutType.SinglePage);
		var input = new CreateUpdateAdmissionFormDto { Sections = [new() { Code = "DETAILS", Fields =
			[new() { Code = "PHOTO_CONSENT", BindingType = AdmissionFormBindingType.Custom, FieldIdentity = "custom:stable",
				BindingKey = "PHOTO_CONSENT", FieldType = AdmissionFormFieldType.Select, TemplateParentAttestation = nativeTemplate }] }] };
		AdmissionFormMetadataStore.WriteExperience(original, input);
		var version = new AdmissionFormDefinition(Guid.NewGuid(), original.TenantId, original.Name, original.Code, original.LayoutType, 2, original.Id);
		AdmissionFormMetadataStore.CopyExperience(original, version);
		var question = input.Sections[0].Fields[0];
		question.Code = "RENAMED"; question.BindingKey = question.Code; question.TemplateParentAttestation = null;
		AdmissionFormMetadataStore.WriteExperience(version, input, copyingDefinition: true);
		var section = new AdmissionFormSectionDefinition(Guid.NewGuid(), version.Id, "DETAILS", "Details", 1, null);
		var field = new AdmissionFormFieldDefinition(Guid.NewGuid(), version.Id, section.Id, question.Code, "New label",
			question.FieldType, question.BindingType, question.BindingKey, false, false, 0, null, null, null, null, null);
		var authored = AdmissionFormAppService.Map(version, [section], [field]).Sections[0].Fields[0];
		var runtime = AdmissionApplicationFormService.MapDefinition(version, [section], [field]).Sections[0].Fields[0];
		authored.TemplateParentAttestation.ShouldBe(nativeTemplate ?? false);
		runtime.TemplateParentAttestation.ShouldBe(nativeTemplate ?? false);
		StudentRecordOfferingLayout.IsParentAttestation(authored).ShouldBe(nativeTemplate ?? false);
	}

	[Fact]
	public void Profile_attestation_recognizes_a_legacy_inquiry_question_after_effective_code_remapping()
	{
		var field = new AdmissionFormFieldDto { Code = "INQ_PHOTO_CONSENT", BindingKey = "PHOTO_CONSENT",
			BindingType = AdmissionFormBindingType.Custom, FieldType = AdmissionFormFieldType.Select,
			InheritedFrom = new() { SourceFieldCode = "PHOTO_CONSENT", SourceBindingKey = "PHOTO_CONSENT" } };
		StudentRecordOfferingLayout.IsParentAttestation(field).ShouldBeTrue();
		field.TemplateParentAttestation = false;
		StudentRecordOfferingLayout.IsParentAttestation(field).ShouldBeFalse();
	}

	[Fact]
	public void Inherited_question_identity_survives_effective_code_changes()
	{
		var family = Guid.NewGuid();
		var first = Source(family, "INTEREST", "custom:stable-interest");
		var renamed = Source(family, "INQ_INTEREST_1", "custom:stable-interest");

		StudentRecordCustomDetailsService.Identity(first, first.Definition!.Sections[0].Fields[0])
			.ShouldBe(StudentRecordCustomDetailsService.Identity(renamed, renamed.Definition!.Sections[0].Fields[0]));
	}

	[Fact]
	public void Unrelated_inherited_questions_do_not_share_current_values_because_their_codes_match()
	{
		var family = Guid.NewGuid();
		var interest = Source(family, "OTHER", "custom:interest");
		var support = Source(family, "OTHER", "custom:support");

		StudentRecordCustomDetailsService.Identity(interest, interest.Definition!.Sections[0].Fields[0])
			.ShouldNotBe(StudentRecordCustomDetailsService.Identity(support, support.Definition!.Sections[0].Fields[0]));
	}

	[Fact]
	public void Legacy_custom_record_identity_remains_unchanged()
	{
		var family = Guid.Parse("97c78924-ae78-4d6d-a7ed-2d258b829fb1");
		var source = Source(family, "NOTE", "custom:unused");
		var field = source.Definition!.Sections[0].Fields[0];
		field.InheritedFrom = null;

		StudentRecordCustomDetailsService.Identity(source, field)
			.ShouldBe("97c78924-ae78-4d6d-a7ed-2d258b829fb1:NOTE:Text:False");
	}

	private static StudentRecordRegistrationSourceDto Source(Guid family, string code, string identity)
	{
		var section = new AdmissionFormSectionDto { Id = Guid.NewGuid(), Code = "DETAILS", Name = "Details" };
		section.Fields.Add(new AdmissionFormFieldDto
		{
			Code = code, Label = "School question", SectionId = section.Id,
			FieldType = AdmissionFormFieldType.Text, BindingType = AdmissionFormBindingType.Custom,
			FieldIdentity = identity, InheritedFrom = new() { FieldIdentity = identity, SourceFieldCode = code }
		});
		return new() { FormFamilyId = family, Definition = new() { Sections = [section] } };
	}
}
