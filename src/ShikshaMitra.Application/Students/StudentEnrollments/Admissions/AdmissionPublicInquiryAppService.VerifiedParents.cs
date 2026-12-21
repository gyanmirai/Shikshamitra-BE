using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Volo.Abp;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public partial class AdmissionPublicInquiryAppService
{
	[Authorize]
	public async Task<VerifiedParentAdmissionInquiryContextDto> GetVerifiedParentContextAsync(string token, VerifiedParentAdmissionInquiryContextInput input)
	{
		var (link, _) = await ResolveLinkAsync(token);
		EnsureVerifiedParentTenant(link.TenantId);
		using var tenant = CurrentTenant.Change(link.TenantId);
		var offering = (await GetLinkOfferingsAsync(link)).SingleOrDefault(row => row.Id == input.AdmissionOfferingId)
			?? throw new BusinessException(AdmissionApplicationErrorCodes.OfferingNotAvailable);
		await availabilityService.EnsureAvailableForPublicAsync(offering);
		var children = await LazyServiceProvider.LazyGetRequiredService<AdmissionPublicInquiryVerifiedParentService>()
			.ReadAsync(link.TenantId!.Value, input.GuardianPhone, input.GuardianEmail);
		return new() { Children = children.Where(row => input.ParentRelationship == null || row.Relationship == input.ParentRelationship)
			.Select(row => new VerifiedParentAdmissionInquiryChildDto
			{ StudentId = row.StudentId, StudentName = row.StudentName, Relationship = row.Relationship }).ToList() };
	}

	[Authorize]
	public Task<PublicAdmissionInquiryReceiptDto> SubmitVerifiedParentAsync(string token, SubmitVerifiedParentAdmissionInquiryDto input)
	{
		if (input.RequestId == null || input.RequestId == Guid.Empty || input.SiblingStudentId == Guid.Empty)
			throw new BusinessException(AdmissionInquiryManagementErrorCodes.InvalidInput);
		return SubmitCoreAsync(token, input, input.SiblingStudentId);
	}

	private void EnsureVerifiedParentTenant(Guid? tenantId)
	{
		if (!tenantId.HasValue || !CurrentUser.Id.HasValue || CurrentUser.TenantId != tenantId)
			throw AdmissionPublicInquiryVerifiedParentService.Denied();
	}
}
