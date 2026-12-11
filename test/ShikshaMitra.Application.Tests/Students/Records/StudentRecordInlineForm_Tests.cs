using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using ShikshaMitra.Students.Records;
using ShikshaMitra.Students.StudentRecords;
using ShikshaMitra.Students.ValueObjects;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Domain.Repositories;
using Xunit;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public partial class AdmissionWorkflowRuntimeIntegration_Tests
{
	[Fact]
	public Task Inline_form_uses_offering_revision_without_rewriting_submitted_evidence() => RunCertificationScenarioAsync(async () =>
	{
		var fixture = await CustomRecordFixtureAsync();
		Task SetStatus(StudentLifeCycleStatusEnum status) => WithUnitOfWorkAsync(async () =>
		{
			var student = await _studentRepository.GetAsync(fixture.Student.Id);
			student.ChangeStatus(status);
			await _studentRepository.UpdateAsync(student, autoSave: true);
		});
		await SetStatus(StudentLifeCycleStatusEnum.Enrolled);
		Task<Guid> Revise(Guid parent, bool updateDetails, params string[] codes) => WithUnitOfWorkAsync(async () =>
		{
			var forms = GetRequiredService<IRepository<AdmissionFormDefinition, Guid>>();
			var original = await forms.GetAsync(parent);
			var form = new AdmissionFormDefinition(Guid.NewGuid(), TestTenantId, original.Name, original.Code, original.LayoutType, original.Version + 1, original.Id);
			var draft = new CreateUpdateAdmissionFormDto { Sections = [new() { Code = "CUSTOM", Fields = codes.Select(code =>
				new CreateUpdateAdmissionFormFieldDto { Code = code, FieldIdentity = $"custom:{original.Code}:{code}", BindingType = AdmissionFormBindingType.Custom,
					TemplateParentAttestation = code == "DECLARATION_ACCEPTED" }).ToList() }] };
			AdmissionFormMetadataStore.WriteExperience(form, draft);
			form.Publish(TestUserId);
			await forms.InsertAsync(form);
			var section = new AdmissionFormSectionDefinition(Guid.NewGuid(), form.Id, "CUSTOM", "Updated details", 1, null);
			await GetRequiredService<IRepository<AdmissionFormSectionDefinition, Guid>>().InsertAsync(section);
			var fields = GetRequiredService<IRepository<AdmissionFormFieldDefinition, Guid>>();
			foreach (var code in codes)
				await fields.InsertAsync(new(Guid.NewGuid(), form.Id, section.Id, code, code,
					code switch { "DECLARATION_ACCEPTED" => AdmissionFormFieldType.Checkbox, "PHOTO_CONSENT" => AdmissionFormFieldType.Select, _ => AdmissionFormFieldType.Text },
					AdmissionFormBindingType.Custom, code, true, false, 1, null, null, null, null, null, null));
			var offerings = GetRequiredService<IRepository<AdmissionOffering, Guid>>();
			var offering = await offerings.GetAsync((await _applicationRepository.GetAsync(fixture.ApplicationId)).AdmissionOfferingId);
			offering.ApplyRegistrationFormVersion(form.Id, updateDetails);
			await offerings.UpdateAsync(offering);
			return form.Id;
		});
		var directory = GetRequiredService<IStudentDirectoryAppService>();
		var offering = await WithUnitOfWorkAsync(async () =>
			await _offeringRepository.GetAsync((await _applicationRepository.GetAsync(fixture.ApplicationId)).AdmissionOfferingId));
		var firstStudent = await CreateExistingStudentAsync(offering, "Aardvark CustomRecord", "Student");
		await GrantCompletedRecordAsync(firstStudent);
		var ordinaryPage = await directory.GetListAsync(new() { AcademicYearId = fixture.Student.AcademicYearId, Search = "CustomRecord", MaxResultCount = 1 });
		ordinaryPage.TotalCount.ShouldBe(2);
		ordinaryPage.Items.Single().StudentId.ShouldBe(firstStudent.Id);
		var pendingFilter = new StudentDirectoryColumnFilterDto { Column = "status", Operator = "equals", Value = "detailsPending" };
		Task<PagedResultDto<StudentDirectoryItemDto>> FilterPendingAsync(bool include = false, string? name = null, int skip = 0) =>
			directory.GetListAsync(new()
			{
				AcademicYearId = fixture.Student.AcademicYearId, Search = "CustomRecord", MaxResultCount = 1, SkipCount = skip,
				IncludePendingDetails = include, ColumnFilters = name == null ? [pendingFilter] :
					[pendingFilter, new() { Column = "name", Operator = "startsWith", Value = name }]
			});
		async Task<int?> GetPendingCountAsync(bool include = true) => (await directory.GetListAsync(new()
			{ StudentId = fixture.Student.Id, IncludePendingDetails = include })).Items.Single().PendingDetailsCount;
		(await GetPendingCountAsync()).ShouldBeNull();
		var intakeOnlyId = await Revise(fixture.DefinitionId, false, "BLOOD", "PRIOR_SCHOOL");
		(await GetPendingCountAsync()).ShouldBeNull();
		var retained = await GetRequiredService<IStudentRecordDetailsAppService>().GetAsync(fixture.Student.Id);
		retained.FormSources.Single().Definition!.Id.ShouldBe(fixture.DefinitionId);
		retained.RegistrationSources.Single().Definition!.Id.ShouldBe(fixture.DefinitionId);

		var formId = await Revise(intakeOnlyId, true, "BLOOD", "PRIOR_SCHOOL", "BUS_STOP", "DECLARATION_ACCEPTED", "PHOTO_CONSENT");
		(await GetPendingCountAsync(false)).ShouldBeNull();
		(await GetPendingCountAsync()).ShouldBe(3);
		var filteredPage = await FilterPendingAsync();
		filteredPage.TotalCount.ShouldBe(1);
		filteredPage.Items.Single().StudentId.ShouldBe(fixture.Student.Id);
		filteredPage.Items.Single().PendingDetailsCount.ShouldBeNull();
		var combinedPage = await FilterPendingAsync(true, "CustomRecord");
		combinedPage.Items.Single().PendingDetailsCount.ShouldBe(3);
		(await FilterPendingAsync(name: "Aardvark")).TotalCount.ShouldBe(0);
		var secondPage = await FilterPendingAsync(skip: 1);
		secondPage.TotalCount.ShouldBe(1);
		secondPage.Items.ShouldBeEmpty();
		var unassigned = Guid.NewGuid();
		await EnsureTestIdentityUserAsync(unassigned, $"pending-unassigned-{unassigned:N}");
		using (_principalAccessor.Change(ProfilePrincipal(unassigned)))
			(await FilterPendingAsync()).TotalCount.ShouldBe(0);
		await SetStatus(StudentLifeCycleStatusEnum.InActive);
		(await GetPendingCountAsync()).ShouldBeNull();
		(await FilterPendingAsync()).TotalCount.ShouldBe(0);
		await SetStatus(StudentLifeCycleStatusEnum.Enrolled);
		var details = await GetRequiredService<IStudentRecordDetailsAppService>().GetAsync(fixture.Student.Id);
		var current = details.FormSources.Single();
		current.Definition!.Id.ShouldBe(formId);
		current.CurrentValues["BLOOD"].GetString().ShouldBe("B+");
		current.CurrentValues["BUS_STOP"].ValueKind.ShouldBe(JsonValueKind.Null);
		current.FormEditableFieldCodes.ShouldNotContain("DECLARATION_ACCEPTED");
		current.NotCollectedFieldCodes.ShouldContain("DECLARATION_ACCEPTED");
		current.FormEditableFieldCodes.ShouldContain("PHOTO_CONSENT");
		current.PreviousDetails.ShouldContain(item => item.Label == "PICKUP" && item.Value.GetString() == "Satellite");
		current.SubmittedDetails.ShouldContain(item => item.Label == "PICKUP" && item.Value.GetString() == "Satellite");
		var original = details.RegistrationSources.Single();
		original.Definition!.Id.ShouldBe(fixture.DefinitionId);
		original.OriginalValues["PICKUP"].GetString().ShouldBe("Satellite");
		var service = GetRequiredService<IStudentRecordFormAppService>();
		(await service.SaveAsync(fixture.Student.Id, InlineFormEdit(await service.GetSnapshotAsync(fixture.Student.Id),
			("PRIOR_SCHOOL", JsonValue.Create("Riverside"))))).Status.ShouldBe("Applied");
		(await GetPendingCountAsync()).ShouldBe(2);
		var updated = await GetRequiredService<IStudentRecordDetailsAppService>().GetAsync(fixture.Student.Id);
		updated.FormSources.Single().CurrentValues["PRIOR_SCHOOL"].GetString().ShouldBe("Riverside");
		updated.RegistrationSources.Single().OriginalValues.ShouldNotContainKey("PRIOR_SCHOOL");
		var stale = await service.GetSnapshotAsync(fixture.Student.Id);
		await Revise(formId, true, "BLOOD", "BUS_STOP");
		var latest = (await GetRequiredService<IStudentRecordDetailsAppService>().GetAsync(fixture.Student.Id)).FormSources.Single();
		latest.PreviousDetails.ShouldContain(item => item.Label == "PRIOR_SCHOOL" && item.Value.GetString() == "Riverside");
		latest.CurrentValues.ShouldNotContainKey("PRIOR_SCHOOL");
		(await Should.ThrowAsync<BusinessException>(() => service.SaveAsync(fixture.Student.Id, InlineFormEdit(stale,
			("BUS_STOP", JsonValue.Create("West")))))).Code.ShouldBe("Students:Records:StaleSnapshot");
		(await GetPendingCountAsync()).ShouldBe(1);
		var mask = StudentRecordsPolicy.Starter();
		mask.Access.Masks = [new() { FieldGroup = "Bank", AllowedRoleNames = ["other-role"] }];
		await SetInlineFormPolicyAsync(mask, 2);
		var restricted = (await GetRequiredService<IStudentRecordDetailsAppService>().GetAsync(fixture.Student.Id)).FormSources.Single();
		(await GetPendingCountAsync()).GetValueOrDefault().ShouldBe(0);
		(await FilterPendingAsync()).TotalCount.ShouldBe(0);
		restricted.FormMaskedFieldCodes.ShouldContain("BLOOD");
		restricted.PreviousDetails.ShouldNotContain(item => item.Label == "PICKUP" || item.Label == "PRIOR_SCHOOL");
		restricted.SubmittedDetails.ShouldNotContain(item => item.Label == "PICKUP");
		await SetInlineFormPolicyAsync(StudentRecordsPolicy.Starter(), 3);
		(await service.SaveAsync(fixture.Student.Id, InlineFormEdit(await service.GetSnapshotAsync(fixture.Student.Id),
			("BUS_STOP", JsonValue.Create("West"))))).Status.ShouldBe("Applied");
		(await GetPendingCountAsync()).ShouldBeNull();
		(await FilterPendingAsync()).TotalCount.ShouldBe(0);
	});

	private static SaveStudentRecordFormDto InlineFormEdit(StudentRecordSectionSnapshotDto snapshot, params (string Code, JsonNode? Value)[] values)
	{
		var payload = JsonNode.Parse(snapshot.Data.GetRawText())!;
		foreach (var value in values) payload["sources"]![0]!["values"]![value.Code] = value.Value;
		return new() { ClientKey = Guid.NewGuid().ToString("N"), Reason = "Correct retained Registration form details", ExpectedSnapshot = snapshot.Snapshot, Payload = JsonSerializer.SerializeToElement(payload) };
	}

	[Fact]
	public Task Returning_student_keeps_both_submissions_when_the_offering_adopts_the_second_layout() => RunCertificationScenarioAsync(async () =>
	{
		var fixture = await CustomRecordFixtureAsync();
		await AddCustomReturningSubmissionAsync(fixture.Student, fixture.DefinitionId, fixture.ApplicationId, false);
		var target = await WithUnitOfWorkAsync(async () =>
		{
			var submitted = await GetRequiredService<StudentRecordRegistrationReader>().GetAsync(fixture.Student.Id);
			var second = submitted.Single(s => !s.IsBaseline);
			var application = await _applicationRepository.GetAsync(second.ApplicationId);
			var offering = await _offeringRepository.GetAsync(application.AdmissionOfferingId);
			offering.ConfigureReferences(offering.WorkflowDefinitionId, offering.InquiryFormDefinitionId, second.FormDefinitionId);
			await _offeringRepository.UpdateAsync(offering);
			return second.FormDefinitionId;
		});
		var reader = GetRequiredService<IStudentRecordDetailsAppService>();
		var details = await reader.GetAsync(fixture.Student.Id);
		details.FormSources.Count.ShouldBe(2);
		details.FormSources.ShouldAllBe(s => s.Definition!.Id == target);
		details.FormSources.Single(s => !s.IsBaseline).SubmittedDetails.ShouldContain(a => a.Label == "Second language" && a.Value.GetString() == "Hindi");
		details.RegistrationSources.Single(s => s.IsBaseline).Definition!.Id.ShouldBe(fixture.DefinitionId);
		details.RegistrationSources.Single(s => !s.IsBaseline).OriginalValues["NEW_FIELD"].GetString().ShouldBe("Hindi");
		var service = GetRequiredService<IStudentRecordFormAppService>();
		await service.SaveAsync(fixture.Student.Id, InlineFormEdit(await service.GetSnapshotAsync(fixture.Student.Id),
			("NEW_FIELD", JsonValue.Create("French"))));
		details = await reader.GetAsync(fixture.Student.Id);
		details.FormSources.ShouldAllBe(s => s.CurrentValues["NEW_FIELD"].GetString() == "French");
		details.RegistrationSources.Single(s => !s.IsBaseline).OriginalValues["NEW_FIELD"].GetString().ShouldBe("Hindi");
	});

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public Task Inline_form_parent_contact_edit_creates_contact_only_parent_and_preserves_original(bool existingFamily) => RunCertificationScenarioAsync(async () =>
	{
		var fixture = await CustomRecordFixtureAsync();
		if (existingFamily) await WithUnitOfWorkAsync(async () =>
		{
			var repository = GetRequiredService<IRepository<StudentFamilyDetail, Guid>>();
			var family = await repository.FindAsync(fixture.Student.Id) ?? await repository.InsertAsync(new(fixture.Student.Id, TestTenantId));
			family.UpdateFatherDetails(new ParentGuardianDetails("Saved father", null, null, "saved.father@example.test", "9000000002", null, null, null, null, null, null, null, null));
			await repository.UpdateAsync(family, autoSave: true);
		});
		var originalJson = await WithUnitOfWorkAsync(async () =>
		{
			var family = await GetRequiredService<IRepository<StudentFamilyDetail, Guid>>().FindAsync(fixture.Student.Id);
			(family?.MotherDetails).ShouldBeNull();
			return (await GetRequiredService<IRepository<AdmissionFormSubmission, Guid>>().GetAsync(fixture.SubmissionId)).SnapshotJson;
		});
		await WithUnitOfWorkAsync(async () =>
		{
			var source = (await GetRequiredService<StudentRecordRegistrationReader>().GetAsync(fixture.Student.Id)).Single();
			await GetRequiredService<IRepository<AdmissionFormFieldDefinition, Guid>>().InsertAsync(new(Guid.NewGuid(), fixture.DefinitionId,
				source.Definition!.Sections.Single().Id, "MOTHER_MOBILE", "Mother's mobile", AdmissionFormFieldType.Phone, AdmissionFormBindingType.System,
				"Mother.Mobile", false, false, 10, null, null, null, null, null, null));
			await GetRequiredService<IRepository<AdmissionFormFieldDefinition, Guid>>().InsertAsync(new(Guid.NewGuid(), fixture.DefinitionId,
				source.Definition.Sections.Single().Id, "IDENTITY_DOCUMENTNAME", "Document name", AdmissionFormFieldType.Text, AdmissionFormBindingType.System,
				"Identity.DocumentName", false, false, 11, null, null, null, null, null, null));
			await GetRequiredService<IRepository<AdmissionFormFieldDefinition, Guid>>().InsertAsync(new(Guid.NewGuid(), fixture.DefinitionId,
				source.Definition.Sections.Single().Id, "APPLICANT_PROFILEPHOTO", "Profile photo", AdmissionFormFieldType.File, AdmissionFormBindingType.System,
				"Applicant.ProfilePhoto", false, false, 12, null, null, null, null, null, null));
		});
		var service = GetRequiredService<IStudentRecordFormAppService>();
		var snapshot = await service.GetSnapshotAsync(fixture.Student.Id);
		var result = await service.SaveAsync(fixture.Student.Id, InlineFormEdit(snapshot, ("MOTHER_MOBILE", JsonValue.Create("9000000001"))));
		result.Status.ShouldBe("Applied");
		await WithUnitOfWorkAsync(async () =>
		{
			var family = await GetRequiredService<IRepository<StudentFamilyDetail, Guid>>().GetAsync(fixture.Student.Id);
			family.MotherDetails!.ContactNo.ShouldBe("9000000001");
			family.MotherDetails.FullName.ShouldBe(string.Empty);
			if (existingFamily)
			{
				family.FatherDetails!.FullName.ShouldBe("Saved father");
				family.FatherDetails.Email.ShouldBe("saved.father@example.test");
				family.FatherDetails.ContactNo.ShouldBe("9000000002");
			}
		});
		var current = (await GetRequiredService<IStudentRecordDetailsAppService>().GetAsync(fixture.Student.Id)).FormSources.Single();
		current.CurrentValues["MOTHER_MOBILE"].GetString().ShouldBe("9000000001");
		current.OriginalValues.ShouldNotContainKey("MOTHER_MOBILE");
		foreach (var code in new[] { "IDENTITY_DOCUMENTNAME", "APPLICANT_PROFILEPHOTO" })
		{
			current.CurrentValues[code].ValueKind.ShouldBe(JsonValueKind.Null);
			current.OriginalValues.ShouldNotContainKey(code);
		}
		(await WithUnitOfWorkAsync(() => GetRequiredService<IRepository<AdmissionFormSubmission, Guid>>().GetAsync(fixture.SubmissionId))).SnapshotJson.ShouldBe(originalJson);
	});

	[Fact]
	public Task Inline_form_save_applies_mapped_and_custom_answers_atomically_without_changing_original_or_generic_approval() => RunCertificationScenarioAsync(async () =>
	{
		var fixture = await CustomRecordFixtureAsync(direct: false, structuredCondition: true);
		var original = await WithUnitOfWorkAsync(() => GetRequiredService<IRepository<AdmissionFormSubmission, Guid>>().GetAsync(fixture.SubmissionId));
		var originalJson = original.SnapshotJson;
		var service = GetRequiredService<IStudentRecordFormAppService>();
		var details = await GetRequiredService<IStudentRecordDetailsAppService>().GetAsync(fixture.Student.Id);
		details.RegistrationSources.Single().EditableFieldCodes.ShouldNotContain("CANONICAL_BLOOD");
		details.FormSources.Single().FormEditableFieldCodes.ShouldContain("CANONICAL_BLOOD");
		var anotherYear = await GetRequiredService<IStudentRecordDetailsAppService>().GetAsync(fixture.Student.Id, Guid.NewGuid());
		anotherYear.RegistrationSources.ShouldBeEmpty(); anotherYear.FormSources.Single().SubmissionId.ShouldBe(fixture.SubmissionId);
		var snapshot = await service.GetSnapshotAsync(fixture.Student.Id);
		var input = InlineFormEdit(snapshot, ("BLOOD", JsonValue.Create("O+")), ("CANONICAL_BLOOD", JsonValue.Create("O+")));
		var result = await service.SaveAsync(fixture.Student.Id, input);
		result.Status.ShouldBe("Applied"); result.RequiredApprovals.ShouldBe(0); result.Section.ShouldBe("registration-form");
		result.RequestedByName.ShouldNotBeNullOrWhiteSpace(); result.AppliedAt.ShouldNotBeNull(); result.Reason.ShouldBe(input.Reason);
		result.Before!.Value.GetProperty("sources")[0].GetProperty("values").GetProperty("CANONICAL_BLOOD").GetString().ShouldBe("B+");
		result.Proposed!.Value.GetProperty("sources")[0].GetProperty("values").GetProperty("CANONICAL_BLOOD").GetString().ShouldBe("O+");
		(await service.SaveAsync(fixture.Student.Id, input)).Id.ShouldBe(result.Id);
		var updated = (await GetRequiredService<IStudentRecordDetailsAppService>().GetAsync(fixture.Student.Id)).FormSources.Single();
		updated.CurrentValues["BLOOD"].GetString().ShouldBe("O+"); updated.CurrentValues["CANONICAL_BLOOD"].GetString().ShouldBe("O+");
		updated.OriginalValues["BLOOD"].GetString().ShouldBe("B+"); updated.OriginalValues["CANONICAL_BLOOD"].GetString().ShouldBe("B+");
		(await WithUnitOfWorkAsync(() => GetRequiredService<IRepository<AdmissionFormSubmission, Guid>>().GetAsync(fixture.SubmissionId))).SnapshotJson.ShouldBe(originalJson);
		input.ClientKey = Guid.NewGuid().ToString("N");
		(await Should.ThrowAsync<BusinessException>(() => service.SaveAsync(fixture.Student.Id, input))).Code.ShouldBe("Students:Records:StaleSnapshot");
		var generic = GetRequiredService<IStudentRecordChangeAppService>();
		(await generic.CreateAsync(CustomCorrection(fixture.Student.Id, await generic.GetSnapshotAsync(fixture.Student.Id, "custom-details"), "BLOOD", JsonValue.Create("A+")!))).Status.ShouldBe("Pending");
	});

	[Fact]
	public Task Inline_form_invalid_mixed_save_rolls_back_and_never_creates_partial_audit() => RunCertificationScenarioAsync(async () =>
	{
		var fixture = await CustomRecordFixtureAsync(structuredCondition: true);
		var service = GetRequiredService<IStudentRecordFormAppService>();
		var input = InlineFormEdit(await service.GetSnapshotAsync(fixture.Student.Id), ("CANONICAL_BLOOD", JsonValue.Create("O+")), ("ZERO", new JsonObject { ["invalid"] = true }));
		(await Should.ThrowAsync<BusinessException>(() => service.SaveAsync(fixture.Student.Id, input))).Code.ShouldBe("Students:Records:InvalidCustomValues");
		(await GetRequiredService<IStudentRecordDetailsAppService>().GetAsync(fixture.Student.Id)).FormSources.Single().CurrentValues["CANONICAL_BLOOD"].GetString().ShouldBe("B+");
		(await WithUnitOfWorkAsync(() => GetRequiredService<IRepository<StudentRecordChange, Guid>>().CountAsync(x => x.StudentId == fixture.Student.Id && x.Section == "registration-form"))).ShouldBe(0);
	});

	[Fact]
	public Task Inline_form_mapped_permission_remains_available_when_unknown_custom_group_is_masked() => RunCertificationScenarioAsync(async () =>
	{
		var fixture = await CustomRecordFixtureAsync(structuredCondition: true);
		var policy = StudentRecordsPolicy.Starter(); policy.Access.Masks = [new() { FieldGroup = "Bank", AllowedRoleNames = ["other-role"] }];
		await SetInlineFormPolicyAsync(policy, 2);
		var details = await GetRequiredService<IStudentRecordDetailsAppService>().GetAsync(fixture.Student.Id);
		details.CustomDetailsMasked.ShouldBeTrue(); details.RegistrationSources.Single().Definition.ShouldBeNull();
		var source = details.FormSources.Single(); source.FormMaskedFieldCodes.ShouldContain("BLOOD");
		source.CurrentValues["BLOOD"].GetString().ShouldBe("Restricted"); source.OriginalValues["BLOOD"].GetString().ShouldBe("Restricted");
		source.FormEditableFieldCodes.ShouldContain("CANONICAL_BLOOD"); source.CurrentValues["CANONICAL_BLOOD"].GetString().ShouldBe("B+");
		var service = GetRequiredService<IStudentRecordFormAppService>();
		var snapshot = await service.GetSnapshotAsync(fixture.Student.Id);
		(await service.SaveAsync(fixture.Student.Id, InlineFormEdit(snapshot, ("CANONICAL_BLOOD", JsonValue.Create("O+"))))).Status.ShouldBe("Applied");
		var restricted = InlineFormEdit(await service.GetSnapshotAsync(fixture.Student.Id), ("BLOOD", JsonValue.Create("A+")));
		(await Should.ThrowAsync<BusinessException>(() => service.SaveAsync(fixture.Student.Id, restricted))).Code.ShouldBe("Students:Records:OwnedFieldChange");
		await SetInlineFormPolicyAsync(StudentRecordsPolicy.Starter(), 3);
		var unmasked = (await GetRequiredService<IStudentRecordDetailsAppService>().GetAsync(fixture.Student.Id)).FormSources.Single();
		unmasked.CurrentValues["BLOOD"].GetString().ShouldBe("B+"); unmasked.CurrentValues["CANONICAL_BLOOD"].GetString().ShouldBe("O+");
	});
	private Task SetInlineFormPolicyAsync(StudentRecordsPolicy policy, int number) => WithUnitOfWorkAsync(async () =>
	{
		var configurations = GetRequiredService<IRepository<StudentRecordsConfiguration, Guid>>();
		var configuration = (await configurations.GetListAsync()).Single(); configuration.SaveDraft(policy.ToJson());
		var version = new StudentRecordsPolicyVersion(Guid.NewGuid(), TestTenantId, configuration.Id, null, number, policy.ToJson());
		await GetRequiredService<IRepository<StudentRecordsPolicyVersion, Guid>>().InsertAsync(version);
		configuration.Publish(version.Id); await configurations.UpdateAsync(configuration, autoSave: true);
	});

	[Fact]
	public Task Inline_form_repeatable_custom_answers_preserve_hidden_values_and_owned_row_structure() => RunCertificationScenarioAsync(async () =>
	{
		var fixture = await CustomRecordFixtureAsync(repeatable: true, canonical: false);
		var service = GetRequiredService<IStudentRecordFormAppService>();
		var snapshot = await service.GetSnapshotAsync(fixture.Student.Id);
		(await service.SaveAsync(fixture.Student.Id, InlineFormEdit(snapshot, ("TRANSPORT", new JsonArray(false, false))))).Status.ShouldBe("Applied");
		var current = (await GetRequiredService<IStudentRecordDetailsAppService>().GetAsync(fixture.Student.Id)).FormSources.Single();
		current.CurrentValues["PICKUP"][0].GetString().ShouldBe("Satellite"); current.CurrentValues["TRANSPORT"][0].GetBoolean().ShouldBeFalse();
	});

	[Fact]
	public Task Inline_form_general_edit_preserves_unrepresented_nullable_details_identity_and_placement() => RunCertificationScenarioAsync(async () =>
	{
		var fixture = await CustomRecordFixtureAsync(structuredCondition: true);
		await WithUnitOfWorkAsync(async () =>
		{
			var source = (await GetRequiredService<StudentRecordRegistrationReader>().GetAsync(fixture.Student.Id)).Single();
			await GetRequiredService<IRepository<AdmissionFormFieldDefinition, Guid>>().InsertAsync(new(Guid.NewGuid(), fixture.DefinitionId,
				source.Definition!.Sections.Single().Id, "FIRST", "First name", AdmissionFormFieldType.Text, AdmissionFormBindingType.System,
				"Applicant.FirstName", true, false, 10, null, null, null, null, null, null));
		});
		var before = await WithUnitOfWorkAsync(async () =>
		{
			var student = (await _studentRepository.GetRegistrationAggregateAsync(fixture.Student.Id))!;
			return new { student.StandardId, student.DivisionId, student.GrNo, student.AdditionalDetail!.CastCategory, student.AdditionalDetail.DateOfBirth,
				student.AdditionalDetail.Gender, student.AdditionalDetail.AdharNo, student.AdditionalDetail.HaveDisability, student.AdditionalDetail.IsBPLStudent };
		});
		var service = GetRequiredService<IStudentRecordFormAppService>();
		(await service.SaveAsync(fixture.Student.Id, InlineFormEdit(await service.GetSnapshotAsync(fixture.Student.Id), ("FIRST", JsonValue.Create("Riya"))))).Status.ShouldBe("Applied");
		await WithUnitOfWorkAsync(async () =>
		{
			var student = (await _studentRepository.GetRegistrationAggregateAsync(fixture.Student.Id))!;
			student.FirstName.ShouldBe("Riya"); student.StandardId.ShouldBe(before.StandardId); student.DivisionId.ShouldBe(before.DivisionId); student.GrNo.ShouldBe(before.GrNo);
			student.AdditionalDetail!.CastCategory.ShouldBe(before.CastCategory); student.AdditionalDetail.DateOfBirth.ShouldBe(before.DateOfBirth);
			student.AdditionalDetail.Gender.ShouldBe(before.Gender); student.AdditionalDetail.AdharNo.ShouldBe(before.AdharNo);
			student.AdditionalDetail.HaveDisability.ShouldBe(before.HaveDisability); student.AdditionalDetail.IsBPLStudent.ShouldBe(before.IsBPLStudent);
		});
	});

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public Task Inline_form_newly_required_always_visible_field_blocks_controller_change(bool repeatable) => RunCertificationScenarioAsync(async () =>
	{
		var fixture = await CustomRecordFixtureAsync(repeatable: repeatable, canonical: false);
		var service = GetRequiredService<IStudentRecordFormAppService>();
		var falseValue = repeatable ? (JsonNode)new JsonArray(false, false) : JsonValue.Create(false)!;
		await service.SaveAsync(fixture.Student.Id, InlineFormEdit(await service.GetSnapshotAsync(fixture.Student.Id), ("TRANSPORT", falseValue)));
		await WithUnitOfWorkAsync(async () =>
		{
			var source = (await GetRequiredService<StudentRecordRegistrationReader>().GetAsync(fixture.Student.Id)).Single();
			await GetRequiredService<IRepository<AdmissionFormFieldDefinition, Guid>>().InsertAsync(new(Guid.NewGuid(), fixture.DefinitionId,
				source.Definition!.Sections.Single().Id, "REQUIRED_NOTE", "Required note", AdmissionFormFieldType.Text, AdmissionFormBindingType.Custom,
				null, false, false, 20, null, null, null, null, null, null, "{\"operator\":\"equals\",\"field\":\"TRANSPORT\",\"value\":\"true\"}"));
		});
		var trueValue = repeatable ? (JsonNode)new JsonArray(true, false) : JsonValue.Create(true)!;
		var invalid = InlineFormEdit(await service.GetSnapshotAsync(fixture.Student.Id), ("TRANSPORT", trueValue));
		var error = await Should.ThrowAsync<BusinessException>(() => service.SaveAsync(fixture.Student.Id, invalid));
		error.Code.ShouldBe("Students:Records:InvalidCustomValues");
		error.Data["FieldErrors"].ShouldBeOfType<Dictionary<string, string>>().ShouldContainKey(repeatable ? "REQUIRED_NOTE[0]" : "REQUIRED_NOTE");
		var current = (await GetRequiredService<IStudentRecordDetailsAppService>().GetAsync(fixture.Student.Id)).FormSources.Single().CurrentValues["TRANSPORT"];
		(repeatable ? current[0] : current).GetBoolean().ShouldBeFalse();
	});

	[Fact]
	public Task Inline_form_binary_answers_remain_readonly_summaries_without_blocking_other_edits() => RunCertificationScenarioAsync(async () =>
	{
		var fixture = await CustomRecordFixtureAsync(largeFile: true);
		var service = GetRequiredService<IStudentRecordFormAppService>();
		var source = (await GetRequiredService<IStudentRecordDetailsAppService>().GetAsync(fixture.Student.Id)).FormSources.Single();
		source.CurrentValues["UPLOAD"].GetString().ShouldBe("Attachment recorded"); source.FormEditableFieldCodes.ShouldNotContain("UPLOAD");
		var snapshot = await service.GetSnapshotAsync(fixture.Student.Id);
		snapshot.Data.GetRawText().Length.ShouldBeLessThan(65536);
		(await service.SaveAsync(fixture.Student.Id, InlineFormEdit(snapshot, ("BLOOD", JsonValue.Create("O+"))))).Status.ShouldBe("Applied");
		var original = await WithUnitOfWorkAsync(() => GetRequiredService<IRepository<AdmissionFormSubmission, Guid>>().GetAsync(fixture.SubmissionId));
		original.SnapshotJson.ShouldContain(new string('A', 70000));
	});

	[Theory]
	[InlineData(AdmissionFormFieldType.MultiSelect)]
	[InlineData(AdmissionFormFieldType.AddressGroup)]
	public Task Inline_form_empty_required_structured_answer_is_rejected(AdmissionFormFieldType type) => RunCertificationScenarioAsync(async () =>
	{
		var fixture = await CustomRecordFixtureAsync(canonical: false);
		await WithUnitOfWorkAsync(async () =>
		{
			var source = (await GetRequiredService<StudentRecordRegistrationReader>().GetAsync(fixture.Student.Id)).Single();
			await GetRequiredService<IRepository<AdmissionFormFieldDefinition, Guid>>().InsertAsync(new(Guid.NewGuid(), fixture.DefinitionId,
				source.Definition!.Sections.Single().Id, "REQUIRED_STRUCTURED", "Required structured answer", type, AdmissionFormBindingType.Custom,
				null, true, false, 21, null, null, null, null, null, null));
		});
		var service = GetRequiredService<IStudentRecordFormAppService>();
		var empty = type == AdmissionFormFieldType.MultiSelect ? (JsonNode)new JsonArray() : new JsonObject();
		var error = await Should.ThrowAsync<BusinessException>(async () => await service.SaveAsync(fixture.Student.Id,
			InlineFormEdit(await service.GetSnapshotAsync(fixture.Student.Id), ("REQUIRED_STRUCTURED", empty))));
		error.Code.ShouldBe("Students:Records:InvalidCustomValues");
		error.Data["FieldErrors"].ShouldBeOfType<Dictionary<string, string>>().ShouldContainKey("REQUIRED_STRUCTURED");
	});
}
