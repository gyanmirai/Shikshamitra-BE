using System;
using System.Linq;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.Students.Portal;
using ShikshaMitra.Students.ValueObjects;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Authorization;
using Volo.Abp.Data;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.Security.Claims;
using Xunit;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public partial class AdmissionWorkflowRuntimeIntegration_Tests
{
	[Fact]
	public Task Public_verified_parent_creates_only_a_new_family_member_and_exact_replay_preserves_accounts() => RunCertificationScenarioAsync(async () =>
	{
		var fixture = await CreatePublicVerifiedParentFixtureAsync();
		var service = GetRequiredService<IAdmissionPublicInquiryAppService>();
		await WithUnitOfWorkAsync(async () =>
		{
			var family = await _familyRepository.GetAsync(fixture.Source.FamilyId!.Value);
			family.SetProperty("AdmissionPublicCaptureTrust", "reviewed"); await _familyRepository.UpdateAsync(family, true);
		});
		var originalFamily = await WithUnitOfWorkAsync(() => _familyRepository.GetAsync(fixture.Source.FamilyId!.Value));
		var originalHash = fixture.User.PasswordHash;
		var familyCount = await WithUnitOfWorkAsync(() => _familyRepository.CountAsync());
		var guardianCount = await WithUnitOfWorkAsync(() => _guardianRepository.CountAsync());
		var input = VerifiedParentSubmission(fixture.Offering, fixture.StudentId);
		using (_principalAccessor.Change(VerifiedParentPrincipal(fixture.User)))
		{
			var context = await service.GetVerifiedParentContextAsync(fixture.Token, new()
			{ AdmissionOfferingId = fixture.Offering.Id, GuardianPhone = "+91 98765 43210", GuardianEmail = "AMIT@EXAMPLE.COM" });
			context.Children.Single().StudentId.ShouldBe(fixture.StudentId);
			context.Children.Single().Relationship.ShouldBe("father");
			(await service.GetVerifiedParentContextAsync(fixture.Token, new()
			{ AdmissionOfferingId = fixture.Offering.Id, GuardianPhone = "9876543210", ParentRelationship = "mother" })).Children.ShouldBeEmpty();
			(await service.GetVerifiedParentContextAsync(fixture.Token, new()
			{ AdmissionOfferingId = fixture.Offering.Id, GuardianPhone = "9876543210", ParentRelationship = "guardian" })).Children.ShouldBeEmpty();
			var receipt = await service.SubmitVerifiedParentAsync(fixture.Token, input);
			(await service.SubmitVerifiedParentAsync(fixture.Token, input)).InquiryNumber.ShouldBe(receipt.InquiryNumber);
			input.RequestId = Guid.NewGuid();
			(await Should.ThrowAsync<BusinessException>(() => service.SubmitVerifiedParentAsync(fixture.Token, input)))
				.Code.ShouldBe(AdmissionErrorCodes.PublicInquiryDuplicateStudent);
		}
		await WithUnitOfWorkAsync(async () =>
		{
			(await _familyRepository.CountAsync()).ShouldBe(familyCount);
			(await _guardianRepository.CountAsync()).ShouldBe(guardianCount);
			var saved = (await GetRequiredService<IRepository<AdmissionInquiry, Guid>>().GetListAsync(row => row.AdmissionOfferingId == fixture.Offering.Id && row.ApplicantName == "New verified child")).Single();
			saved.FamilyId.ShouldBe(fixture.Source.FamilyId);
			saved.ApplicantId.ShouldNotBe(fixture.Source.ApplicantId);
			var applicant = await _applicantRepository.GetAsync(saved.ApplicantId!.Value);
			applicant.ExistingStudentId.ShouldBeNull();
			AdmissionSiblingParentSelection.ReadConfirmation(applicant).ShouldBeNull();
			AdmissionSiblingFamilyLink.HasOwnContact(applicant).ShouldBeTrue();
			(await _familyRepository.GetAsync(originalFamily.Id)).PrimaryGuardianId.ShouldBe(originalFamily.PrimaryGuardianId);
			(await _familyRepository.GetAsync(originalFamily.Id)).GetProperty<string>("AdmissionPublicCaptureTrust").ShouldBe("reviewed");
			(await GetRequiredService<IdentityUserManager>().FindByIdAsync(fixture.User.Id.ToString()))!.PasswordHash.ShouldBe(originalHash);
			(await GetRequiredService<IRepository<StudentPortalAccountLink, Guid>>().CountAsync(row => row.UserId == fixture.User.Id)).ShouldBe(1);
			(await GetRequiredService<IRepository<AdmissionActivity, Guid>>().CountAsync(row => row.InquiryId == saved.Id && row.ActivityType == "VerifiedParentInquiryFamilyLinked")).ShouldBe(1);
		});
		await WithUnitOfWorkAsync(() => GetRequiredService<IRepository<StudentPortalAccountLink, Guid>>().DeleteAsync(fixture.LinkId, true));
		using (_principalAccessor.Change(VerifiedParentPrincipal(fixture.User)))
			await Should.ThrowAsync<AbpAuthorizationException>(() => service.SubmitVerifiedParentAsync(fixture.Token, input));
	});

	[Theory]
	[InlineData("contact")]
	[InlineData("other-child")]
	[InlineData("revoked")]
	[InlineData("unconfirmed")]
	[InlineData("staff")]
	[InlineData("cross-tenant")]
	[InlineData("form-contact")]
	[InlineData("role")]
	[InlineData("email-drift")]
	[InlineData("phone-drift")]
	[InlineData("no-password")]
	public Task Public_verified_parent_rejects_stale_or_unowned_authority_without_partial_capture(string scenario) => RunCertificationScenarioAsync(async () =>
	{
		var fixture = await CreatePublicVerifiedParentFixtureAsync();
		var service = GetRequiredService<IAdmissionPublicInquiryAppService>();
		var input = VerifiedParentSubmission(fixture.Offering, fixture.StudentId);
		if (scenario == "contact") input.GuardianPhone = "9876543211";
		if (scenario == "other-child") input.SiblingStudentId = Guid.NewGuid();
		if (scenario == "form-contact") input.FormValues.Single(row => row.FieldCode == "PHONE").ValueJson = "\"9876543211\"";
		if (scenario == "role") input.FormValues.Add(new() { FieldCode = "PRIMARY", ValueJson = "\"mother\"" });
		if (scenario == "revoked") await WithUnitOfWorkAsync(() => GetRequiredService<IRepository<StudentPortalAccountLink, Guid>>().DeleteAsync(fixture.LinkId, true));
		if (scenario == "unconfirmed") await WithUnitOfWorkAsync(async () =>
		{
			var manager = GetRequiredService<IdentityUserManager>(); var user = (await manager.FindByIdAsync(fixture.User.Id.ToString()))!;
			user.SetEmailConfirmed(false); (await manager.UpdateAsync(user)).Succeeded.ShouldBeTrue();
		});
		if (scenario == "staff") await WithUnitOfWorkAsync(async () =>
		{
			var manager = GetRequiredService<IdentityUserManager>(); var user = (await manager.FindByIdAsync(fixture.User.Id.ToString()))!;
			(await manager.RemoveFromRoleAsync(user, "Parent")).Succeeded.ShouldBeTrue();
		});
		if (scenario == "no-password") await WithUnitOfWorkAsync(async () =>
		{
			var manager = GetRequiredService<IdentityUserManager>(); var user = (await manager.FindByIdAsync(fixture.User.Id.ToString()))!;
			(await manager.RemovePasswordAsync(user)).Succeeded.ShouldBeTrue();
		});
		if (scenario is "email-drift" or "phone-drift") await WithUnitOfWorkAsync(async () =>
		{
			var student = await _studentRepository.GetWithDetailsAsync(fixture.StudentId);
			student.UpdateFamilyInfo(new ParentGuardianDetails("Amit Shah", null, null,
				scenario == "email-drift" ? "changed@example.com" : "amit@example.com", scenario == "phone-drift" ? "9876543211" : "9876543210",
				null, null, null, null, null, null, null, null), null, null, null);
			await _studentRepository.UpdateAsync(student, true);
		});
		if (scenario == "role") await WithUnitOfWorkAsync(async () =>
		{
			var section = (await _formSectionRepository.GetListAsync(row => row.FormDefinitionId == fixture.Offering.InquiryFormDefinitionId)).First();
			await _formFieldRepository.InsertAsync(new(Guid.NewGuid(), section.FormDefinitionId, section.Id, "PRIMARY", "Primary contact",
				AdmissionFormFieldType.Select, AdmissionFormBindingType.System, "Inquiry.ParentRelationship", false, false, 30,
				null, null, null, null, null, "[{\"label\":\"Mother\",\"value\":\"mother\"},{\"label\":\"Father\",\"value\":\"father\"}]"), true);
		});
		var before = await WithUnitOfWorkAsync(() => GetRequiredService<IRepository<AdmissionInquiry, Guid>>().CountAsync());
		using (_principalAccessor.Change(VerifiedParentPrincipal(fixture.User, scenario == "cross-tenant" ? Guid.NewGuid() : TestTenantId)))
			await Should.ThrowAsync<AbpAuthorizationException>(() => service.SubmitVerifiedParentAsync(fixture.Token, input));
		(await WithUnitOfWorkAsync(() => GetRequiredService<IRepository<AdmissionInquiry, Guid>>().CountAsync())).ShouldBe(before);
	});

	[Fact]
	public Task Public_verified_parent_context_contact_mismatch_is_empty_and_anonymous_path_remains_unlinked() => RunCertificationScenarioAsync(async () =>
	{
		var fixture = await CreatePublicVerifiedParentFixtureAsync();
		var service = GetRequiredService<IAdmissionPublicInquiryAppService>();
		using (_principalAccessor.Change(VerifiedParentPrincipal(fixture.User)))
			(await service.GetVerifiedParentContextAsync(fixture.Token, new() { AdmissionOfferingId = fixture.Offering.Id, GuardianPhone = "9876543211", GuardianEmail = "amit@example.com" })).Children.ShouldBeEmpty();
		using (_currentTenant.Change(null))
		using (_principalAccessor.Change(new ClaimsPrincipal(new ClaimsIdentity())))
		{
			await Should.ThrowAsync<AbpAuthorizationException>(() => service.GetVerifiedParentContextAsync(fixture.Token,
				new() { AdmissionOfferingId = fixture.Offering.Id, GuardianPhone = "9876543210" }));
			await service.SubmitPublicAsync(fixture.Token, PublicSiblingInput(fixture.Offering, "Anonymous new child"));
		}
		var saved = await WithUnitOfWorkAsync(() => GetRequiredService<IRepository<AdmissionInquiry, Guid>>().GetAsync(row => row.ApplicantName == "Anonymous new child"));
		saved.FamilyId.ShouldNotBe(fixture.Source.FamilyId);
	});

	private async Task<(AdmissionOffering Offering, AdmissionInquiry Source, string Token, IdentityUser User, Guid StudentId, Guid LinkId)> CreatePublicVerifiedParentFixtureAsync()
	{
		var (offering, source, _) = await CreatePendingFamilyConfirmationFixtureAsync(genericContact: true);
		var student = await WithUnitOfWorkAsync(async () =>
		{
			var child = await CreateExistingStudentAsync(offering, "Existing", "Sibling");
			child.UpdateFamilyInfo(new ParentGuardianDetails("Amit Shah", null, null, "amit@example.com", "9876543210", null, null, null, null, null, null, null, null), null, null, null);
			await _studentRepository.UpdateAsync(child, true);
			var applicant = await _applicantRepository.GetAsync(source.ApplicantId!.Value); applicant.LinkStudent(child.Id); await _applicantRepository.UpdateAsync(applicant, true);
			return child;
		});
		var user = await WithUnitOfWorkAsync(async () =>
		{
			var roles = GetRequiredService<IdentityRoleManager>();
			if (!await roles.RoleExistsAsync("Parent")) (await roles.CreateAsync(new IdentityRole(Guid.NewGuid(), "Parent", TestTenantId))).Succeeded.ShouldBeTrue();
			var manager = GetRequiredService<IdentityUserManager>();
			var parent = new IdentityUser(Guid.NewGuid(), "verified-parent-" + Guid.NewGuid().ToString("N"), "amit@example.com", TestTenantId);
			(await manager.CreateAsync(parent, "Verified-Parent-Password-29!")).Succeeded.ShouldBeTrue();
			(await manager.AddToRoleAsync(parent, "Parent")).Succeeded.ShouldBeTrue(); parent.SetEmailConfirmed(true);
			parent.SetShouldChangePasswordOnNextLogin(false); (await manager.UpdateAsync(parent)).Succeeded.ShouldBeTrue(); return parent;
		});
		var link = await WithUnitOfWorkAsync(() => GetRequiredService<IRepository<StudentPortalAccountLink, Guid>>().InsertAsync(
			new(Guid.NewGuid(), TestTenantId, student.Id, user.Id, "guardian", "father", TestUserId), true));
		var publicLink = await CreatePublicSiblingLinkAsync(GetRequiredService<IAdmissionPublicInquiryAppService>(), offering);
		return (offering, source, publicLink.Token, user, student.Id, link.Id);
	}

	private static ClaimsPrincipal VerifiedParentPrincipal(IdentityUser user, Guid? tenantId = null) => new(new ClaimsIdentity([
		new(AbpClaimTypes.UserId, user.Id.ToString()), new(AbpClaimTypes.UserName, user.UserName),
		new(AbpClaimTypes.TenantId, (tenantId ?? TestTenantId).ToString()), new(AbpClaimTypes.Role, "Parent")], "VerifiedParentTest"));

	private static SubmitVerifiedParentAdmissionInquiryDto VerifiedParentSubmission(AdmissionOffering offering, Guid siblingId)
	{
		var input = JsonSerializer.Deserialize<SubmitVerifiedParentAdmissionInquiryDto>(JsonSerializer.Serialize(PublicSiblingInput(offering, "New verified child")))!;
		input.SiblingStudentId = siblingId; input.RequestId = Guid.NewGuid(); input.GuardianPhone = "+91 9876543210";
		input.GuardianEmail = "amit@example.com"; return input;
	}
}
