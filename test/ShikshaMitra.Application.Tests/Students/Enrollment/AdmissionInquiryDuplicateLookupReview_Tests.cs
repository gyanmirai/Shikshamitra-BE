using System;
using System.Linq;
using System.Threading.Tasks;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Xunit;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public partial class AdmissionWorkflowRuntimeIntegration_Tests
{
	[Fact]
	public Task Inquiry_duplicate_lookup_bounds_weak_names_and_keeps_exact_identity_matches() => RunCertificationScenarioAsync(async () =>
	{
		var offering = await CreateAvailableOfferingAsync((await CreateAndPublishWorkflowAsync()).Id);
		var targetId = Guid.Parse("ffffffff-ffff-ffff-ffff-ffffffffffff");
		var targetBirthDate = new DateTime(2017, 5, 15);
		const string targetPhone = "9876543999";
		await WithUnitOfWorkAsync(async () =>
		{
			var families = GetRequiredService<IRepository<AdmissionFamily, Guid>>();
			var inquiries = GetRequiredService<IRepository<AdmissionInquiry, Guid>>();
			for (var index = 0; index < 56; index++)
			{
				var target = index == 55;
				var family = new AdmissionFamily(Guid.NewGuid(), TestTenantId, $"LOOKUP-{index:D3}");
				await families.InsertAsync(family, false);
				var applicant = new AdmissionApplicant(target ? targetId : Guid.NewGuid(), TestTenantId, family.Id, "Asha", null, null,
					target ? targetBirthDate : targetBirthDate.AddDays(-1), "Female", null, Guid.NewGuid());
				await _applicantRepository.InsertAsync(applicant, false);
				var inquiry = new AdmissionInquiry(Guid.NewGuid(), TestTenantId, $"LOOKUP-{index:D3}", offering.AdmissionCycleId,
					offering.Id, "Asha", target ? targetPhone : $"987650{index:D4}", null, AdmissionInquirySource.Manual, null);
				inquiry.LinkIdentity(family.Id, applicant.Id);
				await inquiries.InsertAsync(inquiry, false);
			}
		});
		var service = GetRequiredService<IAdmissionInquiryAppService>();
		var weak = await service.DuplicateCheckAsync(new() { AdmissionCycleId = offering.AdmissionCycleId, ApplicantName = "a" });
		weak.ShouldBeEmpty();
		var bounded = await service.DuplicateCheckAsync(new() { AdmissionCycleId = offering.AdmissionCycleId, ApplicantName = "asha" });
		bounded.Count.ShouldBe(50);
		var phone = await service.DuplicateCheckAsync(new() { AdmissionCycleId = offering.AdmissionCycleId, ApplicantName = "Asha", GuardianPhone = targetPhone });
		phone.ShouldContain(x => x.ApplicantId == targetId && x.ExistingInquiryMatchesMobile == true);
		var dob = await service.DuplicateCheckAsync(new() { AdmissionCycleId = offering.AdmissionCycleId, ApplicantName = "Asha", ApplicantDateOfBirth = targetBirthDate });
		dob.Single().ApplicantId.ShouldBe(targetId);
	});
}
