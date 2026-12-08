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
