using System;
using System.Linq;
using System.Text.Json;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using Shouldly;
using Xunit;

namespace ShikshaMitra.Students;

public class AdmissionFormInheritanceContextLayout_Tests
{
	[Theory]
	[InlineData(false, false)]
	[InlineData(true, false)]
	[InlineData(true, true)]
	public void Context_only_sections_and_steps_keep_their_union_source_order_before_registration(bool stepper, bool sharedSourceStep)
	{
		var source = Form("Inquiry", stepper,
			Section("RELATIONSHIP", 0, Field("ROLE", "Inquiry.ParentRelationship", 4)),
			Section("ORIGIN", 1, Field("SOURCE", "Inquiry.Source", 3)),
			Section("STUDENT", 2, Field("CHILD", "Applicant.FirstName", 2)));
		if (sharedSourceStep)
			foreach (var section in source.Sections) { section.StepId = source.Sections[0].StepId; section.StepDisplayOrder = 0; }
		var registration = Form("Registration", stepper, Section("ADDITIONAL", 0, Field("EMAIL", "Guardian.Email", 0)));
		var sourceBefore = JsonSerializer.Serialize(source);
		var registrationBefore = JsonSerializer.Serialize(registration);
		var result = AdmissionFormInheritanceComposer.Compose(registration, source, new() { Enabled = true, Sources = [new() { InquiryFormDefinitionId = source.Id }] });
		result.Issues.ShouldBeEmpty();
		var role = result.InquiryContextSections.Single(section => section.Fields.Any(field => field.Code == "ROLE"));
		var origin = result.InquiryContextSections.Single(section => section.Fields.Any(field => field.Code == "SOURCE"));
		var student = result.Definition.Sections.Single(section => section.Fields.Any(field => field.Code == "CHILD"));
		var extra = result.Definition.Sections.Single(section => section.Fields.Any(field => field.Code == "EMAIL"));
		role.DisplayOrder.ShouldBe(0);
		origin.DisplayOrder.ShouldBe(1);
		student.DisplayOrder.ShouldBe(2);
		extra.DisplayOrder.ShouldBe(3);
		if (stepper)
		{
			role.StepDisplayOrder.ShouldBe(0);
			origin.StepDisplayOrder.ShouldBe(sharedSourceStep ? 0 : 1);
			student.StepDisplayOrder.ShouldBe(sharedSourceStep ? 0 : 2);
			extra.StepDisplayOrder.ShouldBe(sharedSourceStep ? 1 : 3);
		}
		JsonSerializer.Serialize(source).ShouldBe(sourceBefore);
		JsonSerializer.Serialize(registration).ShouldBe(registrationBefore);
	}

	[Fact]
	public void Split_context_and_editable_fields_share_section_layout_and_retain_field_order()
	{
		var source = Form("Inquiry", true, Section("MIXED", 0, Field("ROLE", "Inquiry.ParentRelationship", 5), Field("CHILD", "Applicant.FirstName", 8)));
		source.FieldsPerRow = 3;
		var registration = Form("Registration", true, Section("ADDITIONAL", 0, Field("EMAIL", "Guardian.Email", 0)));
		var result = AdmissionFormInheritanceComposer.Compose(registration, source, new() { Enabled = true, Sources = [new() { InquiryFormDefinitionId = source.Id }] });
		result.Issues.ShouldBeEmpty();
		var context = result.InquiryContextSections.Single();
		var editable = result.Definition.Sections.Single(section => section.Fields.Any(field => field.Code == "CHILD"));
		context.Id.ShouldBe(editable.Id);
		context.DisplayOrder.ShouldBe(editable.DisplayOrder);
		context.StepId.ShouldBe(editable.StepId);
		context.StepDisplayOrder.ShouldBe(editable.StepDisplayOrder);
		context.FieldsPerRow.ShouldBe(registration.FieldsPerRow);
		context.Fields.Single().DisplayOrder.ShouldBe(5);
		context.Fields.Single().ReadOnly.ShouldBeTrue();
		editable.Fields.Single().DisplayOrder.ShouldBe(8);
	}

	[Theory]
	[InlineData(true, false)]
	[InlineData(true, true)]
	[InlineData(false, false)]
	public void Registration_step_titles_survive_policy_roundtrip_without_changing_the_inquiry(bool inquiryStepper, bool sharedStep)
	{
		var inquiry = Form("Inquiry", inquiryStepper, Section("DETAILS", 0, Field("NAME", "Applicant.FirstName", 0)), Section("CONTACT", 1, Field("ROLE", "Inquiry.ParentRelationship", 1)));
		var registration = Form("Registration", true, Section("ADDITIONAL", 0, Field("EMAIL", "Guardian.Email", 0)));
		if (sharedStep) inquiry.Sections[1].StepId = inquiry.Sections[0].StepId;
		var before = JsonSerializer.Serialize(inquiry);
		var policy = new AdmissionFormInheritancePolicy { Enabled = true, Sources = [new() { InquiryFormDefinitionId = inquiry.Id,
			StepNames = new() { [inquiryStepper ? "INQ_DETAILS" : "INQUIRY_PAGE"] = "Student Information", ["INQ_CONTACT"] = "Contact Person" } }] };
		policy = JsonSerializer.Deserialize<AdmissionFormInheritancePolicy>(JsonSerializer.Serialize(policy))!;
		var composed = AdmissionFormInheritanceComposer.Compose(registration, inquiry, policy);
		composed.Issues.ShouldBeEmpty();
		composed.Definition.Sections.First().StepName.ShouldBe("Student Information");
		composed.InquiryContextSections.Single().StepName.ShouldBe(inquiryStepper && !sharedStep ? "Contact Person" : "Student Information");
		JsonSerializer.Serialize(inquiry).ShouldBe(before);
	}

	[Fact]
	public void Registration_moves_whole_Inquiry_section_and_context_after_the_destination_sections()
	{
		var source = Form("Inquiry", true,
			Section("STUDENT", 0, Field("CHILD", "Applicant.FirstName", 0)),
			Section("PARENTS", 1, Field("NAME", "Guardian.Name", 0), Field("ROLE", "Inquiry.ParentRelationship", 1)));
		var registration = Form("Registration", true,
			Section("STUDENT", 0, Field("DOB", "Applicant.DateOfBirth", 0)),
			Section("FAMILY", 1, Field("EMAIL", "Guardian.Email", 0)));
		const string sourceRule = """{"fieldCode":"CHILD","operator":"Equals","value":"source"}""";
		const string familyRule = """{"fieldCode":"DOB","operator":"Equals","value":"local"}""";
		source.Sections[1].StepVisibilityRuleJson = sourceRule;
		registration.Sections[1].StepVisibilityRuleJson = familyRule;
		var sourceBefore = JsonSerializer.Serialize(source);
		var policy = JsonSerializer.Deserialize<AdmissionFormInheritancePolicy>($$"""
			{"Enabled":true,"UseRegistrationSteps":true,"Sources":[{"InquiryFormDefinitionId":"{{source.Id}}","SectionPlacements":[{"SourceSectionCode":"PARENTS","TargetStepCode":"FAMILY"}]}]}
			""")!;

		var result = AdmissionFormInheritanceComposer.Compose(registration, source, policy);

		result.Issues.ShouldBeEmpty();
		var parents = result.Definition.Sections.Single(section => section.Code == "INQ_PARENTS");
		var context = result.InquiryContextSections.Single();
		var family = result.Definition.Sections.Single(section => section.Code == "FAMILY");
		parents.StepId.ShouldBe(family.StepId);
		parents.StepCode.ShouldBe("FAMILY");
		parents.DisplayOrder.ShouldBeGreaterThan(family.DisplayOrder);
		context.Id.ShouldBe(parents.Id);
		context.StepId.ShouldBe(family.StepId);
		context.DisplayOrder.ShouldBe(parents.DisplayOrder);
		parents.StepVisibilityRuleJson.ShouldBeNull();
		parents.VisibilityRuleJson.ShouldBe(sourceRule);
		family.StepVisibilityRuleJson.ShouldBeNull();
		family.VisibilityRuleJson.ShouldBe(familyRule);
		parents.Fields.Single().InheritedFrom!.SourceFieldCode.ShouldBe("NAME");
		context.Fields.Single().InheritedFrom!.SourceFieldCode.ShouldBe("ROLE");
		JsonSerializer.Serialize(source).ShouldBe(sourceBefore);
	}

	[Fact]
	public void Registration_field_moves_once_into_the_exact_inquiry_section_and_keeps_its_ownership()
	{
		var source = Form("Inquiry", true, Section("STUDENT_PROFILE", 0,
			Field("CHILD", "Applicant.FirstName", 3), Field("ROLE", "Inquiry.ParentRelationship", 7)));
		var registration = Form("Registration", true, Section("ADDITIONAL", 0,
			Field("DISABILITY_DETAILS", "Applicant.DisabilityDetails", 0)));
		var field = registration.Sections.Single().Fields.Single();
		field.InquirySectionPlacements = new() { [source.Id] = "STUDENT_PROFILE" };
		var sourceBefore = JsonSerializer.Serialize(source);
		var registrationBefore = JsonSerializer.Serialize(registration);
		var policy = new AdmissionFormInheritancePolicy
		{
			Enabled = true, UseRegistrationSteps = true, Sources = [new() { InquiryFormDefinitionId = source.Id }]
		};

		var result = AdmissionFormInheritanceComposer.Compose(registration, source, policy);

		result.Issues.ShouldBeEmpty();
		var section = result.Definition.Sections.Single(item => item.SourceSectionCode == "STUDENT_PROFILE");
		result.Definition.Sections.Single(item => item.Code == "ADDITIONAL").Fields.ShouldBeEmpty();
		var placed = section.Fields.Single(item => item.Id == field.Id);
		placed.SectionId.ShouldBe(section.Id);
		placed.DisplayOrder.ShouldBeGreaterThan(result.InquiryContextSections.Single().Fields.Single().DisplayOrder);
		placed.InheritedFrom.ShouldBeNull();
		placed.BindingKey.ShouldBe("Applicant.DisabilityDetails");
		JsonSerializer.Serialize(source).ShouldBe(sourceBefore);
		JsonSerializer.Serialize(registration).ShouldBe(registrationBefore);

		var differentVersion = Form("Inquiry v2", true, Section("STUDENT_PROFILE", 0,
			Field("CHILD", "Applicant.FirstName", 0)));
		policy.Sources.Add(new() { InquiryFormDefinitionId = differentVersion.Id });
		var fallback = AdmissionFormInheritanceComposer.Compose(registration, differentVersion, policy);
		fallback.Issues.ShouldBeEmpty();
		fallback.Definition.Sections.Single(item => item.Code == "ADDITIONAL")
			.Fields.Single().Id.ShouldBe(field.Id);
	}

	private static AdmissionFormSchema Form(string name, bool stepper, params AdmissionFormSchemaSection[] sections)
	{
		var form = new AdmissionFormSchema { Id = Guid.NewGuid(), Name = name, LayoutType = stepper ? AdmissionFormLayoutType.Stepper : AdmissionFormLayoutType.SinglePage, Sections = sections.ToList() };
		foreach (var section in sections)
		{
			section.FormDefinitionId = form.Id;
			foreach (var field in section.Fields) { field.FormDefinitionId = form.Id; field.SectionId = section.Id; }
		}
		return form;
	}
	private static AdmissionFormSchemaSection Section(string code, int order, params AdmissionFormSchemaField[] fields) => new()
	{
		Id = Guid.NewGuid(), Code = code, Name = code, DisplayOrder = order,
		StepId = Guid.NewGuid(), StepDisplayOrder = order, StepName = code, Fields = fields.ToList()
	};
	private static AdmissionFormSchemaField Field(string code, string binding, int order) => new()
	{
		Id = Guid.NewGuid(), Code = code, Label = code, BindingType = AdmissionFormBindingType.System,
		BindingKey = binding, FieldType = AdmissionFormFieldType.Text, DisplayOrder = order, Required = true
	};
}
