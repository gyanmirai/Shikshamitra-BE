using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Shouldly;
using Volo.Abp.Content;
using Volo.Abp.Data;
using Volo.Abp.Domain.Repositories;
using Xunit;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public partial class AdmissionWorkflowRuntimeIntegration_Tests
{
	[Fact]
	public async Task DocumentReminder_reuses_the_authorized_link_until_required_evidence_arrives()
	{
		using var tenant = _currentTenant.Change(TestTenantId);
		using var principal = _principalAccessor.Change(BuildAdminPrincipal());
		var fixture = await ParentFixtureAsync(withDocuments: true);
		var config = GetRequiredService<IConfiguration>();
		var previousClientUrl = config["App:ClientUrl"];
		config["App:ClientUrl"] = "https://school.example.test";
		try
		{
			var preview = (await ReadDocumentReminderAsync(fixture.Application.Id)).ShouldNotBeNull();
			preview.RegistrationId.ShouldBe(fixture.GrantId);
			preview.Recipient.Email.ShouldBe("mother@example.test");
			preview.PrivateLink.ShouldBeNull();
			var publish = (await ReadDocumentReminderAsync(fixture.Application.Id, includeLink: true)).ShouldNotBeNull();
			publish.PrivateLink.ShouldBe($"https://school.example.test/admission-registration#token={fixture.Token}");

			var parent = GetRequiredService<IAdmissionParentRegistrationPublicAppService>();
			var context = await parent.GetAsync(fixture.Token);
			var proof = context.Documents.Single();
			using var file = new RemoteStreamContent(new MemoryStream(HandoffPdf), "proof.pdf", "application/pdf", HandoffPdf.Length);
			await parent.UploadAsync(fixture.Token, proof.StageInstanceId, proof.Code, new()
			{
				File = file, SnapshotToken = context.SnapshotToken, IdempotencyKey = "document-reminder-proof"
			});
			(await ReadDocumentReminderAsync(fixture.Application.Id)).ShouldBeNull();
		}
		finally
		{
			config["App:ClientUrl"] = previousClientUrl;
		}
	}

	[Theory]
	[InlineData("optional")]
	[InlineData("expired")]
	[InlineData("revoked")]
	[InlineData("contact changed")]
	public async Task DocumentReminder_skips_ineligible_grants(string condition)
	{
		using var tenant = _currentTenant.Change(TestTenantId);
		using var principal = _principalAccessor.Change(BuildAdminPrincipal());
		var fixture = await ParentFixtureAsync(withDocuments: true, optionalDocument: condition == "optional");
		if (condition == "expired") await ExpireParentRegistrationAsync(fixture.GrantId);
		if (condition == "revoked")
		{
			var staff = GetRequiredService<IAdmissionParentRegistrationAppService>();
			var current = await staff.GetAsync(fixture.Application.Id);
			await staff.RevokeAsync(fixture.Application.Id, new()
			{
				ConcurrencyStamp = current.ConcurrencyStamp, IdempotencyKey = "document-reminder-revoke"
			});
		}
		if (condition == "contact changed")
			await WithUnitOfWorkAsync(async () =>
			{
				var applicant = await _applicantRepository.GetAsync(fixture.Application.ApplicantId);
				applicant.SetProperty("AdmissionStudentField.Mother.Email", "changed@example.test");
				await _applicantRepository.UpdateAsync(applicant, true);
			});

		(await ReadDocumentReminderAsync(fixture.Application.Id)).ShouldBeNull();
	}

	[Fact]
	public async Task DocumentReminder_can_refer_to_the_previously_delivered_correction_link()
	{
		using var tenant = _currentTenant.Change(TestTenantId);
		using var principal = _principalAccessor.Change(BuildAdminPrincipal());
		var fixture = await ParentFixtureAsync(withDocuments: true);
		var parent = GetRequiredService<IAdmissionParentRegistrationPublicAppService>();
		var proof = (await parent.GetAsync(fixture.Token)).Documents.Single();
		var staff = GetRequiredService<IAdmissionParentRegistrationAppService>();
		var current = await staff.GetAsync(fixture.Application.Id);
		var correction = await staff.RequestCorrectionsAsync(fixture.Application.Id, new()
		{
			ConcurrencyStamp = current.ConcurrencyStamp, IdempotencyKey = "document-reminder-correction",
			RecipientRelationship = "mother", Notes = "Upload the required document.",
			Documents = [new() { StageInstanceId = proof.StageInstanceId, RequirementCode = proof.Code }]
		});
		var correctionId = correction.Request.ShouldNotBeNull().Id;
		await WithUnitOfWorkAsync(async () =>
		{
			var grants = GetRequiredService<IRepository<AdmissionParentRegistration, Guid>>();
			var grant = await grants.GetAsync(correctionId);
			grant.SetDelivery("Sent");
			grant.ProtectedToken.ShouldBeEmpty();
			await grants.UpdateAsync(grant, true);
		});

		var source = (await ReadDocumentReminderAsync(fixture.Application.Id, includeLink: true)).ShouldNotBeNull();
		source.RegistrationId.ShouldBe(correctionId);
		source.Recipient.Email.ShouldBe("mother@example.test");
		source.PrivateLink.ShouldBeNull();
	}

	private Task<AdmissionFamilyDocumentReminder?> ReadDocumentReminderAsync(Guid applicationId, bool includeLink = false) =>
		WithUnitOfWorkAsync(async () =>
		{
			var application = await GetRequiredService<IRepository<AdmissionApplication, Guid>>().GetAsync(applicationId);
			return await GetRequiredService<AdmissionFamilyDocumentReminderSource>().ReadAsync(application, includeLink);
		});
}
