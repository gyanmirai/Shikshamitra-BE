using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Shouldly;
using Volo.Abp;
using Xunit;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public partial class AdmissionWorkflowRuntimeIntegration_Tests
{
	[Theory]
	[InlineData(AdmissionFormPurpose.Inquiry)]
	[InlineData(AdmissionFormPurpose.Registration)]
	public Task Form_replaces_a_saved_custom_question_with_a_new_code_and_preserves_other_identities(AdmissionFormPurpose purpose) =>
		RunCertificationScenarioAsync(async () =>
		{
			var draft = await _formAppService.CreateAsync(new() { Name = $"Replace custom question {purpose}", Purpose = purpose });
			var input = JsonSerializer.Deserialize<CreateUpdateAdmissionFormDto>(JsonSerializer.Serialize(draft))!;
			var section = input.Sections[0];
			section.Fields.Add(new() { Code = "CUSTOM_1", Label = "Transport preference", FieldType = AdmissionFormFieldType.Text,
				BindingKey = "CUSTOM_1", BindingType = AdmissionFormBindingType.Custom, FieldIdentity = "custom:old" });
			section.Fields.Add(new() { Code = "CUSTOM_2", Label = "Keep this question", FieldType = AdmissionFormFieldType.Text,
				BindingKey = "CUSTOM_2", BindingType = AdmissionFormBindingType.Custom, FieldIdentity = "custom:keep" });
			draft = await _formAppService.UpdateAsync(draft.Id, input);
			draft = await _formAppService.GetAsync(draft.Id);
			input = JsonSerializer.Deserialize<CreateUpdateAdmissionFormDto>(JsonSerializer.Serialize(draft))!;
			section = input.Sections[0];
			section.Fields.RemoveAll(field => field.Code == "CUSTOM_1");
			section.Fields.Add(new() { Code = "CUSTOM_3", Label = "Emergency contact", FieldType = AdmissionFormFieldType.Text,
				BindingKey = "CUSTOM_3", BindingType = AdmissionFormBindingType.Custom, FieldIdentity = "custom:new" });
			draft = await _formAppService.UpdateAsync(draft.Id, input);
			var fields = (await _formAppService.GetAsync(draft.Id)).Sections.SelectMany(item => item.Fields).ToList();
			fields.ShouldNotContain(field => field.Code == "CUSTOM_1");
			fields.Single(field => field.Code == "CUSTOM_2").FieldIdentity.ShouldBe("custom:keep");
			fields.Single(field => field.Code == "CUSTOM_3").FieldIdentity.ShouldBe("custom:new");
			(await _formAppService.PublishAsync(draft.Id, draft.ConcurrencyStamp)).Status.ShouldBe(AdmissionFormStatus.Published);
		});

	[Theory]
	[InlineData(AdmissionFormFieldType.Static, AdmissionFormFieldType.Text)]
	[InlineData(AdmissionFormFieldType.File, AdmissionFormFieldType.Text)]
	[InlineData(AdmissionFormFieldType.Static, AdmissionFormFieldType.Static)]
	public Task Form_publication_rejects_visibility_rules_referencing_non_answer_fields(AdmissionFormFieldType type, AdmissionFormFieldType dependentType) =>
		RunCertificationScenarioAsync(async () =>
		{
			var draft = await _formAppService.CreateAsync(new() { Name = $"Rule answer source {type} {dependentType}", Purpose = AdmissionFormPurpose.Registration });
			var input = JsonSerializer.Deserialize<CreateUpdateAdmissionFormDto>(JsonSerializer.Serialize(draft))!;
			var section = input.Sections[0];
			section.Fields.Add(new() { Code = "NON_ANSWER", Label = "School instructions", FieldType = type,
				BindingKey = "NON_ANSWER", BindingType = AdmissionFormBindingType.Custom });
			section.Fields.Add(new() { Code = "DEPENDENT", Label = "Dependent question", FieldType = dependentType,
				BindingKey = "DEPENDENT", BindingType = AdmissionFormBindingType.Custom,
				VisibilityRuleJson = "{\"field\":\"NON_ANSWER\",\"operator\":\"Equals\",\"value\":\"Yes\"}" });
			draft = await _formAppService.UpdateAsync(draft.Id, input);
			(await _formAppService.ValidateAsync(draft.Id)).Errors.ShouldContain($"{AdmissionFormErrorCodes.InvalidRuleReference}:DEPENDENT");
			(await Should.ThrowAsync<BusinessException>(() => _formAppService.PublishAsync(draft.Id, draft.ConcurrencyStamp))).Code
				.ShouldBe(AdmissionFormErrorCodes.InvalidDefinition);
		});

	[Theory]
	[InlineData("Equals", "\"Bus service\"", false)]
	[InlineData("Equals", "\"BUS_SERVICE\"", true)]
	[InlineData("In", "[\"BUS_SERVICE\",\"WALK\"]", true)]
	[InlineData("In", "[\"Bus service\",\"WALK\"]", false)]
	[InlineData("Equals", "\"\"", true)]
	public Task Form_publication_checks_conditional_choice_values_not_display_labels(string operation, string value, bool valid) =>
		RunCertificationScenarioAsync(async () =>
		{
			var draft = await _formAppService.CreateAsync(new() { Name = "Conditional transport choice", Purpose = AdmissionFormPurpose.Registration });
			var input = JsonSerializer.Deserialize<CreateUpdateAdmissionFormDto>(JsonSerializer.Serialize(draft))!;
			var section = input.Sections[0];
			section.Fields.Add(new() { Code = "TRANSPORT", Label = "Transport preference", FieldType = AdmissionFormFieldType.Select,
				BindingKey = "TRANSPORT", BindingType = AdmissionFormBindingType.Custom,
				OptionsJson = "[{\"value\":\"BUS_SERVICE\",\"label\":\"Bus service\"},{\"value\":\"WALK\",\"label\":\"Walk\"}]" });
			section.Fields.Add(new() { Code = "PICKUP", Label = "Pickup point", FieldType = AdmissionFormFieldType.Text,
				BindingKey = "PICKUP", BindingType = AdmissionFormBindingType.Custom,
				VisibilityRuleJson = $"{{\"field\":\"TRANSPORT\",\"operator\":\"{operation}\",\"value\":{value}}}" });
			draft = await _formAppService.UpdateAsync(draft.Id, input);
			var validation = await _formAppService.ValidateAsync(draft.Id);

			if (valid) validation.Errors.ShouldBeEmpty();
			else validation.Errors.ShouldContain("InvalidRuleValue:PICKUP");
		});

	[Theory]
	[InlineData(AdmissionFormPurpose.Inquiry)]
	[InlineData(AdmissionFormPurpose.Registration)]
	public Task Form_incomplete_empty_section_can_be_saved_and_reopened_as_draft(AdmissionFormPurpose purpose) =>
		RunCertificationScenarioAsync(async () =>
		{
			var draft = await _formAppService.CreateAsync(new() { Name = $"Incomplete section {purpose}", Purpose = purpose });
			var input = JsonSerializer.Deserialize<CreateUpdateAdmissionFormDto>(JsonSerializer.Serialize(draft))!;
			input.Sections.Add(new() { Code = "UNFINISHED", Name = "Unfinished section" });
			draft = await _formAppService.UpdateAsync(draft.Id, input);
			var reopened = await _formAppService.GetAsync(draft.Id);
			reopened.Status.ShouldBe(AdmissionFormStatus.Draft);
			reopened.Sections.Single(section => section.Code == "UNFINISHED").Fields.ShouldBeEmpty();
		});

	[Fact]
	public Task Form_publication_still_rejects_student_bindings_in_repeatable_sections() =>
		RunCertificationScenarioAsync(async () =>
		{
			var draft = await _formAppService.CreateAsync(new() { Name = "Repeatable student binding", Purpose = AdmissionFormPurpose.Registration });
			var input = JsonSerializer.Deserialize<CreateUpdateAdmissionFormDto>(JsonSerializer.Serialize(draft))!;
			input.Sections.Add(new()
			{
				Code = "SIBLINGS", Name = "Siblings", IsRepeatable = true, MinEntries = 0, MaxEntries = 5,
				Fields = [new() { Code = "PLACE_OF_BIRTH", Label = "Place of birth", FieldType = AdmissionFormFieldType.Text,
					BindingType = AdmissionFormBindingType.System, BindingKey = "Applicant.PlaceOfBirth" }]
			});
			draft = await _formAppService.UpdateAsync(draft.Id, input);
			(await _formAppService.ValidateAsync(draft.Id)).Errors.ShouldContain("Admissions.FormRepeatableSystemBinding:SIBLINGS");
		});

	[Fact]
	public Task Registration_field_in_reused_inquiry_section_survives_save_reopen_and_publish() => RunCertificationScenarioAsync(async () =>
	{
		var inquiry = await _formAppService.CreateAsync(new() { Name = "Placement source Inquiry", Purpose = AdmissionFormPurpose.Inquiry });
		inquiry = await _formAppService.PublishAsync(inquiry.Id, inquiry.ConcurrencyStamp);
		var sourceSection = inquiry.Sections.Single();
		var registration = await _formAppService.CreateAsync(new()
		{
			Name = "Field placement Registration",
			LayoutType = AdmissionFormLayoutType.Stepper,
			Inheritance = new() { Enabled = true, Sources = [new() { InquiryFormDefinitionId = inquiry.Id }] },
			Sections = [new() { Code = "ADDITIONAL", Name = "Additional details", Fields = [new()
			{
				Code = "DISABILITY", Label = "Disability details", FieldType = AdmissionFormFieldType.Textarea,
				BindingType = AdmissionFormBindingType.System, BindingKey = "Applicant.DisabilityDetails"
			}] }]
		});
		registration = await _formAppService.PublishAsync(registration.Id, registration.ConcurrencyStamp);
		var draft = await _formAppService.CreateNewVersionAsync(registration.Id);
		var input = JsonSerializer.Deserialize<CreateUpdateAdmissionFormDto>(JsonSerializer.Serialize(draft))!;
		var field = input.Sections.SelectMany(section => section.Fields).Single(item => item.Code == "DISABILITY");
		field.InquirySectionPlacements = new() { [inquiry.Id] = sourceSection.Code };
		await _formAppService.UpdateAsync(draft.Id, input);

		var reopened = await _formAppService.GetAsync(draft.Id);
		reopened.Sections.Single(section => section.Code == "ADDITIONAL").Fields.Single()
			.InquirySectionPlacements![inquiry.Id].ShouldBe(sourceSection.Code);
		(await _formAppService.ValidateAsync(reopened.Id)).Errors.ShouldBeEmpty();
		var preview = await _formAppService.GetSavedInheritancePreviewAsync(reopened.Id, inquiry.Id);
		AssertPlacement(preview);
		var published = await _formAppService.PublishAsync(reopened.Id, reopened.ConcurrencyStamp);
		published.Status.ShouldBe(AdmissionFormStatus.Published);
		AssertPlacement(await GetRequiredService<AdmissionFormInheritanceService>().ComposeAsync(published.Id, inquiry.Id));
		JsonSerializer.Serialize((await _formAppService.GetAsync(inquiry.Id)).Sections).ShouldBe(JsonSerializer.Serialize(inquiry.Sections));

		void AssertPlacement(AdmissionFormInheritancePreviewDto composition)
		{
			composition.IsValid.ShouldBeTrue();
			var section = composition.Definition.Sections.Single(item => item.SourceSectionCode == sourceSection.Code);
			var placed = section.Fields.Single(item => item.Code == "DISABILITY");
			placed.SectionId.ShouldBe(section.Id);
			placed.InheritedFrom.ShouldBeNull();
			placed.ReadOnly.ShouldBeFalse();
			section.Fields.ShouldContain(item => item.InheritedFrom != null);
			composition.Definition.Sections.SelectMany(item => item.Fields).Count(item => item.Code == "DISABILITY").ShouldBe(1);
		}
	});

	[Theory]
	[InlineData(AdmissionFormPurpose.Inquiry)]
	[InlineData(AdmissionFormPurpose.Registration)]
	public Task Unchanged_form_versions_can_be_saved_but_only_a_change_from_the_latest_can_publish(AdmissionFormPurpose purpose) =>
		RunCertificationScenarioAsync(async () =>
		{
			var first = await _formAppService.CreateAsync(new() { Name = $"{purpose} version publication", Purpose = purpose });
			first = await _formAppService.PublishAsync(first.Id, first.ConcurrencyStamp);
			var draft = await _formAppService.CreateNewVersionAsync(first.Id);
			var input = JsonSerializer.Deserialize<CreateUpdateAdmissionFormDto>(JsonSerializer.Serialize(draft))!;
			draft = await _formAppService.UpdateAsync(draft.Id, input);
			(await _formAppService.ValidateAsync(draft.Id)).Errors.ShouldBe(["Admissions.FormVersionUnchanged:1"]);
			var failure = await Should.ThrowAsync<BusinessException>(() => _formAppService.PublishAsync(draft.Id, draft.ConcurrencyStamp));
			failure.Code.ShouldBe("Admissions.FormVersionUnchanged");
			failure.Data["Version"].ShouldBe(1);
			var retained = await _formAppService.GetAsync(draft.Id);
			retained.Status.ShouldBe(AdmissionFormStatus.Draft);
			retained.ConcurrencyStamp.ShouldBe(draft.ConcurrencyStamp);

			input.ConcurrencyStamp = retained.ConcurrencyStamp;
			if (purpose == AdmissionFormPurpose.Inquiry)
				input.Description = "Student and guardian details";
			else
				input.PrintSettings!.ShowSignature = !input.PrintSettings.ShowSignature;
			draft = await _formAppService.UpdateAsync(draft.Id, input);
			var second = await _formAppService.PublishAsync(draft.Id, draft.ConcurrencyStamp);
			second.Version.ShouldBe(2);

			// History restores an older definition as a draft with a new version number.
			var rollback = await _formAppService.CreateNewVersionAsync(first.Id);
			rollback.ParentVersionId.ShouldBe(first.Id);
			(await _formAppService.CompareVersionsAsync(first.Id, rollback.Id)).Changes.ShouldBeEmpty();
			(await _formAppService.ValidateAsync(rollback.Id)).IsValid.ShouldBeTrue();
			rollback = await _formAppService.PublishAsync(rollback.Id, rollback.ConcurrencyStamp);
			rollback.Version.ShouldBe(3);
			rollback.Status.ShouldBe(AdmissionFormStatus.Published);
			(await _formAppService.GetAsync(first.Id)).Status.ShouldBe(AdmissionFormStatus.Published);
			(await _formAppService.GetAsync(second.Id)).Status.ShouldBe(AdmissionFormStatus.Published);

			var fromFirst = await _formAppService.CreateNewVersionAsync(first.Id);
			(await _formAppService.ValidateAsync(fromFirst.Id)).Errors.ShouldBe(["Admissions.FormVersionUnchanged:3"]);
			var archived = await _formAppService.ArchiveAsync(rollback.Id, rollback.ConcurrencyStamp);
			(await _formAppService.ValidateAsync(fromFirst.Id)).IsValid.ShouldBeTrue();
			var fourth = await _formAppService.PublishAsync(fromFirst.Id, fromFirst.ConcurrencyStamp);
			fourth.Version.ShouldBe(4);
			var restored = await _formAppService.RestoreAsync(archived.Id, archived.ConcurrencyStamp);
			restored.Id.ShouldBe(rollback.Id);
			restored.Status.ShouldBe(AdmissionFormStatus.Published);
		});

	[Fact]
	public Task Form_version_conflicts_identify_the_existing_draft_without_rewriting_history() => RunCertificationScenarioAsync(async () =>
	{
		var source = await _formAppService.CreateAsync(new() { Name = "Version integrity Inquiry", Purpose = AdmissionFormPurpose.Inquiry });
		source = await _formAppService.PublishAsync(source.Id, source.ConcurrencyStamp);
		var draft = await _formAppService.CreateNewVersionAsync(source.Id);
		var conflict = await Should.ThrowAsync<BusinessException>(() => _formAppService.CreateNewVersionAsync(source.Id));
		conflict.Code.ShouldBe("Admissions.FormDraftAlreadyExists");
		conflict.Data["DraftId"].ShouldBe(draft.Id);
		var invalidSource = await Should.ThrowAsync<BusinessException>(() => _formAppService.CreateNewVersionAsync(draft.Id));
		invalidSource.Code.ShouldBe("Admissions.FormVersionSourceRequired");
		var versions = await _formAppService.GetVersionsAsync(source.Id);
		versions.Count.ShouldBe(2);
		versions.Single(item => item.Id == source.Id).Status.ShouldBe(AdmissionFormStatus.Published);
		(await _formAppService.CompareVersionsAsync(source.Id, draft.Id)).Changes.ShouldBeEmpty();
	});

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public Task Form_version_cannot_leave_its_original_family_when_an_api_changes_its_code(bool legacyWithoutParent) => RunCertificationScenarioAsync(async () =>
	{
		var source = await _formAppService.CreateAsync(new() { Name = "Stable Inquiry family", Purpose = AdmissionFormPurpose.Inquiry });
		source = await _formAppService.PublishAsync(source.Id, source.ConcurrencyStamp);
		AdmissionFormDto draft;
		if (legacyWithoutParent)
		{
			var legacy = new AdmissionFormDefinition(Guid.NewGuid(), TestTenantId, source.Name, source.Code,
				source.LayoutType, version: 2, purpose: source.Purpose);
			await WithUnitOfWorkAsync(() => _formRepository.InsertAsync(legacy, autoSave: true));
			draft = await _formAppService.GetAsync(legacy.Id);
		}
		else draft = await _formAppService.CreateNewVersionAsync(source.Id);
		var update = JsonSerializer.Deserialize<CreateUpdateAdmissionFormDto>(JsonSerializer.Serialize(draft))!;
		update.Code = $"DETACHED_{Guid.NewGuid():N}";
		var failure = await Should.ThrowAsync<BusinessException>(() => _formAppService.UpdateAsync(draft.Id, update));
		failure.Code.ShouldBe("Admissions.FormVersionCodeImmutable");
		var retained = await _formAppService.GetAsync(draft.Id);
		retained.Code.ShouldBe(source.Code);
		retained.ParentVersionId.ShouldBe(legacyWithoutParent ? null : source.Id);
		retained.Version.ShouldBe(2);
		JsonSerializer.Serialize((await _formAppService.GetAsync(source.Id)).Sections).ShouldBe(JsonSerializer.Serialize(source.Sections));
	});
}
