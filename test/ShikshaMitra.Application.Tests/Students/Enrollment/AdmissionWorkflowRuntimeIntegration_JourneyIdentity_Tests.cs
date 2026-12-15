using System;
using System.Linq;
using System.Threading.Tasks;
using Shouldly;
using Xunit;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public partial class AdmissionWorkflowRuntimeIntegration_Tests
{
	[Fact]
	public Task Journey_identity_activation_allows_a_student_without_a_surname() => RunCertificationScenarioAsync(async () =>
	{
		var offering = await CreateOptionalIntakeOfferingAsync();
		await WithUnitOfWorkAsync(async () =>
		{
			var formIds = new[] { offering.ApplicationFormDefinitionId!.Value, offering.InquiryFormDefinitionId!.Value };
			var fields = await _formFieldRepository.GetListAsync(field => Enumerable.Contains(formIds, field.FormDefinitionId) && field.BindingKey == "Applicant.LastName");
			foreach (var field in fields) await _formFieldRepository.DeleteAsync(field, true);
		});
		var validation = await WithUnitOfWorkAsync(async () =>
			await _offeringValidator.ValidateForActivationAsync(await _offeringRepository.GetAsync(offering.Id)));
		validation.Errors.ShouldNotContain(error => error.Code == AdmissionOfferingValidationCodes.ApplicationFormIdentityIncomplete);
		await WithUnitOfWorkAsync(async () =>
		{
			var stored = await _offeringRepository.GetAsync(offering.Id);
			var result = await GetRequiredService<AdmissionOfferingCommandService>().ActivateAsync(stored.Id, stored.ConcurrencyStamp);
			result.IsActive.ShouldBeTrue();
		});
	});
	[Theory]
	[InlineData(AdmissionEntryMode.DirectRegistration, false)]
	[InlineData(AdmissionEntryMode.Both, false)]
	public Task Journey_identity_both_entry_modes_can_collect_missing_legacy_gender(AdmissionEntryMode mode, bool identityMissing) => RunCertificationScenarioAsync(async () =>
	{
		var offering = await CreateOptionalIntakeOfferingAsync();
		await WithUnitOfWorkAsync(async () =>
		{
			var registrationId = offering.ApplicationFormDefinitionId!.Value;
			var fields = await _formFieldRepository.GetListAsync(field => field.FormDefinitionId == registrationId);
			foreach (var field in fields.Where(field => field.BindingKey is "Applicant.FirstName" or "Applicant.LastName" or "Applicant.DateOfBirth" or "Applicant.Gender"))
				await _formFieldRepository.DeleteAsync(field, true);
			var sectionId = Guid.NewGuid();
			await _formSectionRepository.InsertAsync(new AdmissionFormSectionDefinition(sectionId, registrationId,
				"DIRECT_SURNAME", "Student surname", 99, null), true);
			await _formFieldRepository.InsertAsync(new AdmissionFormFieldDefinition(Guid.NewGuid(), registrationId, sectionId,
				"DIRECT_LAST_NAME", "Surname", AdmissionFormFieldType.Text, AdmissionFormBindingType.System, "Applicant.LastName",
				true, false, 0, null, null, null, null, null), true);
			var inquiryFields = await _formFieldRepository.GetListAsync(field => field.FormDefinitionId == offering.InquiryFormDefinitionId!.Value);
			foreach (var field in inquiryFields.Where(field => field.BindingKey == "Applicant.Gender"))
				await _formFieldRepository.DeleteAsync(field, true);
			var stored = await _offeringRepository.GetAsync(offering.Id);
			stored.UpdateRouting(AdmissionTrack.Management, mode, false);
			await _offeringRepository.UpdateAsync(stored, true);
		});
		var activation = await WithUnitOfWorkAsync(async () =>
			await _offeringValidator.ValidateForActivationAsync(await _offeringRepository.GetAsync(offering.Id)));
		activation.Errors.Any(error => error.Code == AdmissionOfferingValidationCodes.ApplicationFormIdentityIncomplete).ShouldBe(identityMissing);
	});

	[Fact]
	public Task Journey_identity_missing_legacy_gender_can_be_collected_in_registration() => RunCertificationScenarioAsync(async () =>
	{
		var offering = await CreateOptionalIntakeOfferingAsync();
		await WithUnitOfWorkAsync(async () =>
		{
			var registrationFields = await _formFieldRepository.GetListAsync(field => field.FormDefinitionId == offering.ApplicationFormDefinitionId!.Value);
			foreach (var field in registrationFields.Where(field => field.BindingKey is "Applicant.LastName" or "Applicant.Gender"))
				await _formFieldRepository.DeleteAsync(field, true);
			var inquiryFields = await _formFieldRepository.GetListAsync(field => field.FormDefinitionId == offering.InquiryFormDefinitionId!.Value);
			foreach (var field in inquiryFields.Where(field => field.BindingKey is "Applicant.LastName" or "Applicant.Gender"))
				await _formFieldRepository.DeleteAsync(field, true);
		});
		var runtime = await WithUnitOfWorkAsync(async () =>
			await _offeringValidator.ValidateStoredAsync(await _offeringRepository.GetAsync(offering.Id)));
		runtime.Errors.ShouldNotContain(error => error.Code == AdmissionOfferingValidationCodes.ApplicationFormIdentityIncomplete);
		var activation = await WithUnitOfWorkAsync(async () =>
			await _offeringValidator.ValidateForActivationAsync(await _offeringRepository.GetAsync(offering.Id)));
		activation.Errors.ShouldNotContain(error => error.Code == AdmissionOfferingValidationCodes.ApplicationFormIdentityIncomplete);
		var input = ManagedInquiryInput(offering);
		input.FormValues.RemoveAll(value => value.FieldCode == "APPLICANT_GENDER");
		var inquiries = GetRequiredService<IAdmissionInquiryAppService>();
		var saved = await inquiries.CreateAsync(input);
		saved = await inquiries.UpdateAsync(saved.Id, InquiryStatusUpdate(saved, AdmissionInquiryStatus.Interested));
		var application = await _applicationAppService.StartAsync(saved.ApplicantId!.Value, offering.Id, saved.Id);
		var runtimeForm = await _applicationAppService.GetFormAsync(application.Id);
		var question = runtimeForm.Definition.Sections.SelectMany(section => section.Fields).Single(field => field.BindingKey == "Applicant.Gender");
		question.Required.ShouldBeTrue();
		question.ReadOnly.ShouldBeFalse();
		var published = await _formAppService.GetAsync(offering.ApplicationFormDefinitionId!.Value);
		published.Sections.SelectMany(section => section.Fields).ShouldNotContain(field => field.BindingKey == "Applicant.Gender");
	});
}
