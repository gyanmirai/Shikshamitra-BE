using System;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NSubstitute;
using ShikshaMitra.HttpApi.Controllers.Student.Enrollment.Admissions;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using Shouldly;
using Xunit;

namespace ShikshaMitra.HttpApi.Tests.Students.Enrollment;

public class VerifiedParentInquiryApiContract_Tests
{
	[Fact]
	public void Verified_parent_inquiry_requires_separate_authenticated_contracts()
	{
		typeof(IAdmissionPublicInquiryAppService).GetMethod("GetVerifiedParentContextAsync").ShouldNotBeNull();
		typeof(IAdmissionPublicInquiryAppService).GetMethod("SubmitVerifiedParentAsync").ShouldNotBeNull();
	}

	[Fact]
	public void Verified_parent_routes_never_inherit_the_anonymous_controller_or_accept_family_authority()
	{
		var type = typeof(VerifiedParentAdmissionInquiriesController);
		type.GetCustomAttribute<AuthorizeAttribute>().ShouldNotBeNull();
		type.GetCustomAttribute<AllowAnonymousAttribute>().ShouldBeNull();
		foreach (var name in new[] { "GetVerifiedParentContextAsync", "SubmitVerifiedParentAsync" })
		{
			var method = typeof(AdmissionPublicInquiryAppService).GetMethod(name)!;
			method.GetCustomAttribute<AuthorizeAttribute>().ShouldNotBeNull();
			method.GetCustomAttribute<AllowAnonymousAttribute>().ShouldBeNull();
		}
		typeof(SubmitVerifiedParentAdmissionInquiryDto).GetProperties().Select(property => property.Name)
			.ShouldNotContain(name => name == "ExistingFamilyId" || name == "ExistingParentApplicantId" || name == "TenantId" || name == "ParentUserId");
		new SubmitVerifiedParentAdmissionInquiryDtoValidator().Validate(new SubmitVerifiedParentAdmissionInquiryDto { SiblingStudentId = Guid.NewGuid(), GuardianPhone = "9876543210" }).IsValid.ShouldBeFalse();
	}

	[Fact]
	public async Task Verified_parent_controller_forwards_context_and_returns_only_inquiry_receipt()
	{
		var service = Substitute.For<IAdmissionPublicInquiryAppService>();
		var controller = new VerifiedParentAdmissionInquiriesController(service);
		var contextInput = new VerifiedParentAdmissionInquiryContextInput { AdmissionOfferingId = Guid.NewGuid(), GuardianPhone = "9876543210", ParentRelationship = "father" };
		service.GetVerifiedParentContextAsync("public-token", contextInput).Returns(new VerifiedParentAdmissionInquiryContextDto());
		(await controller.ContextAsync("public-token", contextInput)).Children.ShouldBeEmpty();
		var input = new SubmitVerifiedParentAdmissionInquiryDto { RequestId = Guid.NewGuid(), SiblingStudentId = Guid.NewGuid(), GuardianPhone = "9876543210" };
		service.SubmitVerifiedParentAsync("public-token", input).Returns(new PublicAdmissionInquiryReceiptDto("INQ-2026-000001"));
		(await controller.SubmitAsync("public-token", input)).ShouldBeOfType<AcceptedResult>().Value
			.ShouldBeOfType<PublicAdmissionInquiryReceiptDto>().InquiryNumber.ShouldBe("INQ-2026-000001");
		await service.Received(1).SubmitVerifiedParentAsync("public-token", input);
		await service.DidNotReceiveWithAnyArgs().SubmitPublicAsync(default!, default!);
	}

	[Fact]
	public async Task Anonymous_controller_returns_only_the_new_inquiry_receipt()
	{
		var service = Substitute.For<IAdmissionPublicInquiryAppService>();
		var controller = new PublicAdmissionInquiriesController(service);
		var input = new SubmitPublicAdmissionInquiryDto { RequestId = Guid.NewGuid() };
		service.SubmitPublicAsync("public-token", input).Returns(new PublicAdmissionInquiryReceiptDto("INQ-2026-000002"));
		(await controller.SubmitAsync("public-token", input)).ShouldBeOfType<AcceptedResult>().Value
			.ShouldBeOfType<PublicAdmissionInquiryReceiptDto>().InquiryNumber.ShouldBe("INQ-2026-000002");
		typeof(PublicAdmissionInquiryReceiptDto).GetProperties().Select(property => property.Name).ShouldBe(new[] { "InquiryNumber" });
	}
}
