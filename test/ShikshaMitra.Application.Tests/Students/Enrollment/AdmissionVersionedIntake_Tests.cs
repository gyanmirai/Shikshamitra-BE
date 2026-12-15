using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Shouldly;
using Xunit;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public partial class AdmissionWorkflowRuntimeIntegration_Tests
{
	[Fact]
	public Task Reviewed_registration_publication_keeps_intake_and_admitted_layout_audiences_separate() => RunCertificationScenarioAsync(async () =>
	{
		var offering = await CreateOptionalIntakeOfferingAsync();
		var v1 = offering.ApplicationFormDefinitionId!.Value;
		var first = await CreateApplicantAsync("Intake v1");
		var active = await StartFixtureApplicationAsync(first.Id, offering.Id);

		async Task<AdmissionFormDto> Apply(Guid parent, string code, bool updateDetails)
		{
			var draft = await _formAppService.CreateNewVersionAsync(parent);
			var input = JsonSerializer.Deserialize<CreateUpdateAdmissionFormDto>(JsonSerializer.Serialize(draft))!;
			input.Sections.Last().Fields.Add(new()
			{
				Code = code, Label = code, DisplayOrder = input.Sections.Last().Fields.Count + 100,
				BindingType = AdmissionFormBindingType.Custom, BindingKey = code, FieldType = AdmissionFormFieldType.Text
			});
			draft = await _formAppService.UpdateAsync(draft.Id, input);
			var review = await _formAppService.GetPublicationImpactAsync(draft.Id);
			var command = new ApplyAdmissionVersionDto { ReviewToken = review.ReviewToken, ConcurrencyStamp = review.ConcurrencyStamp,
				UpdateAdmittedStudentDetails = updateDetails };
			var published = await _formAppService.ApplyVersionAsync(draft.Id, command);
			(await _formAppService.ApplyVersionAsync(draft.Id, command)).Id.ShouldBe(published.Id);
			command.UpdateAdmittedStudentDetails = !updateDetails;
			await Should.ThrowAsync<Volo.Abp.BusinessException>(() => _formAppService.ApplyVersionAsync(draft.Id, command));
			return published;
		}

		var v2 = await Apply(v1, "QA_SECOND", false);
		var v3 = await Apply(v2.Id, "QA_THIRD", false);
		await WithUnitOfWorkAsync(async () =>
		{
			var stored = await _offeringRepository.GetAsync(offering.Id);
			stored.ApplicationFormDefinitionId.ShouldBe(v3.Id);
			stored.AdmittedStudentFormDefinitionId.ShouldBe(v1);
			(await _applicationRepository.GetAsync(active.Id)).FormDefinitionId.ShouldBe(v1);
		});
		var newApplicant = await CreateApplicantAsync("Intake v3");
		var started = await StartFixtureApplicationAsync(newApplicant.Id, offering.Id);
		(await _applicationAppService.GetFormAsync(started.Id)).FormDefinitionId.ShouldBe(v3.Id);
		var v4 = await Apply(v3.Id, "QA_FOURTH", true);
		await WithUnitOfWorkAsync(async () =>
		{
			var stored = await _offeringRepository.GetAsync(offering.Id);
			stored.ApplicationFormDefinitionId.ShouldBe(v4.Id);
			stored.AdmittedStudentFormDefinitionId.ShouldBeNull();
			(await _applicationRepository.GetAsync(started.Id)).FormDefinitionId.ShouldBe(v3.Id);
		});
	});

	[Fact]
	public Task Reviewed_publication_keeps_saved_inquiry_on_its_form_and_stage() => RunCertificationScenarioAsync(async () =>
	{
		var offering = await CreateOptionalIntakeOfferingAsync();
		var inquiries = GetRequiredService<IAdmissionInquiryAppService>();
		var first = await inquiries.CreateAsync(ManagedInquiryInput(offering));
		var form = await _formAppService.CreateNewVersionAsync(offering.ApplicationFormDefinitionId!.Value);
		var edit = JsonSerializer.Deserialize<CreateUpdateAdmissionFormDto>(JsonSerializer.Serialize(form))!;
		edit.Sections.Last().Fields.Add(new() { Code = "PREVIOUS_SCHOOL", Label = "Previous school", DisplayOrder = 100,
			BindingType = AdmissionFormBindingType.Custom, BindingKey = "PreviousSchool", FieldType = AdmissionFormFieldType.Text });
		form = await _formAppService.UpdateAsync(form.Id, edit);
		await ApplyFormVersionAsync(form.Id);
		var workflow = await _workflowAppService.CreateNewVersionAsync(offering.WorkflowDefinitionId!.Value);
		var workflowEdit = JsonSerializer.Deserialize<CreateUpdateAdmissionWorkflowDto>(JsonSerializer.Serialize(workflow))!;
		workflowEdit.Description = "Check the updated intake process";
		workflow = await _workflowAppService.UpdateAsync(workflow.Id, workflowEdit);
		var review = await _workflowAppService.GetPublicationImpactAsync(workflow.Id);
		review.BlockingReasons.ShouldBeEmpty();
		await _workflowAppService.ApplyVersionAsync(workflow.Id, new() { ConcurrencyStamp = review.ConcurrencyStamp, ReviewToken = review.ReviewToken });

		var second = await inquiries.CreateAsync(ManagedInquiryInput(offering));
		foreach (var saved in new[] { first, second })
		{
			var interested = await inquiries.UpdateAsync(saved.Id, InquiryStatusUpdate(saved, AdmissionInquiryStatus.Interested));
			var application = await _applicationAppService.StartAsync(interested.ApplicantId!.Value, offering.Id, interested.Id);
			var stored = await _applicationRepository.GetAsync(application.Id);
			stored.FormDefinitionId.ShouldBe(saved.Id == first.Id ? offering.ApplicationFormDefinitionId.Value : form.Id);
			stored.WorkflowDefinitionId.ShouldBe(saved.Id == first.Id ? offering.WorkflowDefinitionId.Value : workflow.Id);
			var formData = await _applicationAppService.GetFormAsync(application.Id);
			formData.Definition.Sections.SelectMany(section => section.Fields).Any(field => field.Code == "PREVIOUS_SCHOOL").ShouldBe(saved.Id == second.Id);
		}
	});
}
