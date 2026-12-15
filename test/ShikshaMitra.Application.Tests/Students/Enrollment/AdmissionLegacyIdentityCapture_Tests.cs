using System;
using System.Linq;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using Shouldly;
using Xunit;

namespace ShikshaMitra.Students.Enrollment;

public class AdmissionLegacyIdentityCapture_Tests
{
	[Fact]
	public void Missing_legacy_identity_is_collected_in_the_frozen_instance()
	{
		var id = Guid.NewGuid();
		var definition = new AdmissionFormDto { Id = id, Version = 1, Purpose = AdmissionFormPurpose.Registration };
		AdmissionLegacyIdentityCapture.Prepare(definition, needsBirthDate: true, needsGender: true).ShouldBeTrue();
		var instance = new AdmissionFormInstance(Guid.NewGuid(), null, Guid.NewGuid(), id, 1);
		AdmissionEffectiveFormStore.Freeze(instance, new() { Definition = definition });
		var questions = AdmissionEffectiveFormStore.Read(instance)!.Definition.Sections.Single().Fields;
		questions.Select(field => field.BindingKey).ShouldBe(new[] { "Applicant.DateOfBirth", "Applicant.Gender" });
		questions.All(field => field.Required && !field.ReadOnly && field.DefaultValue == null).ShouldBeTrue();
	}

	[Theory]
	[InlineData(true, false)]
	[InlineData(false, true)]
	public void Governed_forms_and_conditional_questions_keep_their_definitions(bool governed, bool conditional)
	{
		var form = new AdmissionFormDto { CoreFieldPolicyVersion = governed ? 1 : null, Sections = [new() { Fields = [new()
		{
			BindingKey = "Applicant.Gender", BindingType = AdmissionFormBindingType.System, FieldType = AdmissionFormFieldType.Select,
			VisibilityRuleJson = conditional ? "{}" : null
		}] }] };
		AdmissionLegacyIdentityCapture.Prepare(form, needsBirthDate: false, needsGender: true).ShouldBeFalse();
		form.Sections.Single().Fields.Single().Required.ShouldBeFalse();
	}
}
