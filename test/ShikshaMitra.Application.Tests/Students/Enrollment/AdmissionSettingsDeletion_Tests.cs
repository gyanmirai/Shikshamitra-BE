using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Data;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Xunit;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public partial class AdmissionWorkflowRuntimeIntegration_Tests
{
	[Fact]
	public Task Offering_list_filters_by_exact_workflow_version_before_paging() => RunCertificationScenarioAsync(async () =>
	{
		var first = await CreateOptionalIntakeOfferingAsync();
		var second = await CreateOptionalIntakeOfferingAsync();
		var service = GetRequiredService<IAdmissionOfferingAppService>();
		first.WorkflowDefinitionId.ShouldNotBe(second.WorkflowDefinitionId);
		var result = await service.GetListAsync(new AdmissionOfferingListInput
		{
			WorkflowDefinitionId = first.WorkflowDefinitionId,
			MaxResultCount = 1
		});
		result.TotalCount.ShouldBe(1);
		var row = result.Items.ShouldHaveSingleItem();
		row.Id.ShouldBe(first.Id);
		row.WorkflowDefinitionId.ShouldBe(first.WorkflowDefinitionId);
	});

	[Fact]
	public Task Offering_deletion_resolves_the_listed_id_and_reports_an_already_removed_offering_as_missing() => RunCertificationScenarioAsync(async () =>
	{
		var offering = await CreateOptionalIntakeOfferingAsync();
		var service = GetRequiredService<IAdmissionOfferingAppService>();
		var review = GetRequiredService<IAdmissionSettingsDeletionAppService>();
		var input = new AdmissionOfferingListInput { AdmissionCycleId = offering.AdmissionCycleId };
		var listed = (await service.GetListAsync(input)).Items.Single(row => row.Id == offering.Id);

		var deletion = await review.GetAsync("offering", listed.Id);
		deletion.CanDelete.ShouldBeTrue();
		await service.DeleteAsync(listed.Id, deletion.Target.ConcurrencyStamp);

		(await service.GetListAsync(input)).Items.Any(row => row.Id == listed.Id).ShouldBeFalse();
		await Should.ThrowAsync<EntityNotFoundException>(() => service.DeleteAsync(listed.Id, deletion.Target.ConcurrencyStamp));
		await Should.ThrowAsync<EntityNotFoundException>(() => review.GetAsync("offering", listed.Id));
	});

	[Fact]
	public Task Settings_deletion_lists_deepest_dependencies_first_and_deletes_each_explicitly() => RunCertificationScenarioAsync(async () =>
	{
		var offering = await CreateOptionalIntakeOfferingAsync();
		var cycleName = (await WithUnitOfWorkAsync(() => _cycleRepository.GetAsync(offering.AdmissionCycleId))).Name;
		var formId = offering.ApplicationFormDefinitionId!.Value;
		var workflowId = offering.WorkflowDefinitionId!.Value;
		var service = GetRequiredService<IAdmissionSettingsDeletionAppService>();
		var form = await service.GetAsync("form", formId);
		form.CanDelete.ShouldBeFalse();
		form.Dependencies.Select(row => row.Id).ShouldBe(new Guid?[] { offering.Id, workflowId });
		form.Dependencies[0].CanDelete.ShouldBeTrue();
		form.Dependencies[0].Context.ShouldBe(new AdmissionSettingsDeletionContextDto("Admission period", cycleName));
		form.Dependencies[1].CanDelete.ShouldBeFalse();
		form.Dependencies[1].Context.ShouldBeNull();
		form.Dependencies[1].Reason.ShouldBe($"Delete {offering.Name} first.");

		await Should.ThrowAsync<BusinessException>(() => service.DeleteAsync("form", formId, form.Target.ConcurrencyStamp));
		(await service.GetAsync("offering", offering.Id)).CanDelete.ShouldBeTrue();
		await service.DeleteAsync("offering", offering.Id, form.Dependencies[0].ConcurrencyStamp);

		form = await service.GetAsync("form", formId);
		form.CanDelete.ShouldBeFalse();
		var workflow = form.Dependencies.ShouldHaveSingleItem();
		workflow.Id.ShouldBe(workflowId);
		workflow.CanDelete.ShouldBeTrue();
		await service.DeleteAsync("workflow", workflowId, workflow.ConcurrencyStamp);

		form = await service.GetAsync("form", formId);
		form.CanDelete.ShouldBeTrue();
		form.Dependencies.ShouldBeEmpty();
		await service.DeleteAsync("form", formId, form.Target.ConcurrencyStamp);
		await Should.ThrowAsync<EntityNotFoundException>(() => service.GetAsync("form", formId));
		(await service.GetAsync("cycle", offering.AdmissionCycleId)).Target.Name.ShouldBe(cycleName);
	});

	[Fact]
	public Task Settings_deletion_rechecks_a_saved_inquiry_after_a_clean_preview() => RunCertificationScenarioAsync(async () =>
	{
		var offering = await CreateOptionalIntakeOfferingAsync();
		var service = GetRequiredService<IAdmissionSettingsDeletionAppService>();
		var preview = await service.GetAsync("offering", offering.Id);
		preview.CanDelete.ShouldBeTrue();

		var inquiries = GetRequiredService<IRepository<AdmissionInquiry, Guid>>();
		const string number = "DELETE-PROTECTION-01";
		await WithUnitOfWorkAsync(() => inquiries.InsertAsync(new AdmissionInquiry(Guid.NewGuid(), TestTenantId,
			number, offering.AdmissionCycleId, offering.Id, "Settings deletion fixture", "9876543210", null,
			AdmissionInquirySource.Manual, null), autoSave: true));

		await Should.ThrowAsync<BusinessException>(() => service.DeleteAsync("offering", offering.Id, preview.Target.ConcurrencyStamp));
		await Should.ThrowAsync<BusinessException>(() => GetRequiredService<IAdmissionOfferingAppService>()
			.DeleteAsync(offering.Id, preview.Target.ConcurrencyStamp));
		var blocked = await service.GetAsync("offering", offering.Id);
		blocked.CanDelete.ShouldBeFalse();
		blocked.Records.Select(row => row.Number).ShouldContain(number);
	});

	[Fact]
	public Task Settings_deletion_protects_the_specific_public_link_used_for_intake() => RunCertificationScenarioAsync(async () =>
	{
		var offering = await CreateOptionalIntakeOfferingAsync();
		var links = GetRequiredService<IAdmissionPublicInquiryAppService>();
		var input = FormLinkInput(offering);
		var used = await links.CreateLinkAsync(input);
		input.Name = "Unused link for the same form";
		var unused = await links.CreateLinkAsync(input);
		var inquiries = GetRequiredService<IRepository<AdmissionInquiry, Guid>>();
		await WithUnitOfWorkAsync(async () =>
		{
			var inquiry = new AdmissionInquiry(Guid.NewGuid(), TestTenantId, "DELETE-PUBLIC-01", offering.AdmissionCycleId,
				offering.Id, "Public link fixture", "9876543210", null, AdmissionInquirySource.Website, used.Name);
			inquiry.SetProperty(AdmissionPublicInquirySubmissionProperties.LinkId, used.Id.ToString("N"));
			await inquiries.InsertAsync(inquiry, autoSave: true);
		});

		var service = GetRequiredService<IAdmissionSettingsDeletionAppService>();
		var protectedLink = await service.GetAsync("public-link", used.Id);
		protectedLink.CanDelete.ShouldBeFalse();
		protectedLink.Records.Select(row => row.Number).ShouldContain("DELETE-PUBLIC-01");
		await Should.ThrowAsync<BusinessException>(() => service.DeleteAsync("public-link", used.Id, protectedLink.Target.ConcurrencyStamp));
		var review = await service.GetAsync("public-link", unused.Id);
		review.CanDelete.ShouldBeTrue();
		await service.DeleteAsync("public-link", unused.Id, review.Target.ConcurrencyStamp);
		(await links.GetLinksAsync()).ShouldHaveSingleItem().Id.ShouldBe(used.Id);
	});

	[Fact]
	public Task Settings_deletion_protects_a_form_pinned_by_an_inquiry_after_the_offering_changes() => RunCertificationScenarioAsync(async () =>
	{
		var offering = await CreateOptionalIntakeOfferingAsync();
		var previousForm = new AdmissionFormDefinition(Guid.NewGuid(), TestTenantId, "Earlier inquiry form",
			"EARLIER_INQUIRY", AdmissionFormLayoutType.SinglePage, purpose: AdmissionFormPurpose.Inquiry);
		previousForm.Publish(TestUserId);
		var pin = AdmissionIntakeVersions.Current(offering) with { InquiryFormId = previousForm.Id };
		await WithUnitOfWorkAsync(async () =>
		{
			await _formRepository.InsertAsync(previousForm, autoSave: true);
			var inquiry = new AdmissionInquiry(Guid.NewGuid(), TestTenantId, "DELETE-PIN-01", offering.AdmissionCycleId,
				offering.Id, "Form version fixture", "9876543210", null, AdmissionInquirySource.Manual, null);
			inquiry.SetProperty(AdmissionIntakeVersions.PinProperty, JsonSerializer.Serialize(pin));
			await GetRequiredService<IRepository<AdmissionInquiry, Guid>>().InsertAsync(inquiry, autoSave: true);
		});

		var service = GetRequiredService<IAdmissionSettingsDeletionAppService>();
		var review = await service.GetAsync("form", previousForm.Id);
		review.Dependencies.ShouldBeEmpty();
		review.CanDelete.ShouldBeFalse();
		review.Records.Select(row => row.Number).ShouldContain("DELETE-PIN-01");
		await Should.ThrowAsync<BusinessException>(() => service.DeleteAsync("form", previousForm.Id, review.Target.ConcurrencyStamp));
	});
}
