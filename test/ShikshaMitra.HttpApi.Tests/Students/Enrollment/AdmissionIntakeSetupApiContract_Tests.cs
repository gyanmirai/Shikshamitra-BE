using System;
using System.Linq;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HttpApi.Controllers.Student.Enrollment.Admissions;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using Shouldly;
using Xunit;

namespace ShikshaMitra.HttpApi.Tests.Students.Enrollment;

public class AdmissionIntakeSetupApiContract_Tests
{
	[Fact]
	public void Counsellor_Lookup_Should_Keep_View_Permission_And_Optional_Role_Filter()
	{
		var method = typeof(AdmissionIntakeProfilesController).GetMethod(nameof(AdmissionIntakeProfilesController.GetCounsellorsAsync))!;
		method.GetCustomAttributes(typeof(HttpGetAttribute), true).Cast<HttpGetAttribute>().Single().Template.ShouldBe("counsellors");
		method.GetCustomAttributes(typeof(AuthorizeAttribute), true).Cast<AuthorizeAttribute>()
			.ShouldContain(attribute => attribute.Policy == ShikshaMitraSubmodulePermissions.Students.AdmissionOfferings.View);
		var parameter = method.GetParameters().Single(item => item.Name == "counsellorOnly");
		parameter.ParameterType.ShouldBe(typeof(bool));
		parameter.DefaultValue.ShouldBe(false);
		parameter.GetCustomAttributes(typeof(FromQueryAttribute), true).Length.ShouldBe(1);
		typeof(AdmissionIntakeProfileAppService).GetMethod(nameof(AdmissionIntakeProfileAppService.GetCounsellorsAsync))!
			.GetCustomAttributes(typeof(AuthorizeAttribute), true).Cast<AuthorizeAttribute>()
			.ShouldContain(attribute => attribute.Policy == ShikshaMitraSubmodulePermissions.Students.AdmissionOfferings.View);
	}

	[Fact]
	public void Public_Link_Options_Should_Require_Offering_View_And_Bind_The_Period_From_Query()
	{
		var method = typeof(AdmissionPublicInquiryLinksController).GetMethod(nameof(AdmissionPublicInquiryLinksController.GetOptionsAsync))!;
		method.GetCustomAttributes(typeof(HttpGetAttribute), true).Cast<HttpGetAttribute>().Single().Template.ShouldBe("options");
		method.GetCustomAttributes(typeof(AuthorizeAttribute), true).Cast<AuthorizeAttribute>()
			.ShouldContain(attribute => attribute.Policy == ShikshaMitraSubmodulePermissions.Students.AdmissionOfferings.View);
		method.GetCustomAttributes(typeof(AllowAnonymousAttribute), true).ShouldBeEmpty();
		method.GetParameters().Single().GetCustomAttributes(typeof(FromQueryAttribute), true).Length.ShouldBe(1);
		typeof(AdmissionPublicInquiryAppService).GetMethod(nameof(AdmissionPublicInquiryAppService.GetLinkOptionsAsync))!
			.GetCustomAttributes(typeof(AuthorizeAttribute), true).Cast<AuthorizeAttribute>()
			.ShouldContain(attribute => attribute.Policy == ShikshaMitraSubmodulePermissions.Students.AdmissionOfferings.View);
	}

	[Fact]
	public void Controller_Should_Expose_Historical_Reads_Without_Retired_Setup_Writes()
	{
		var controller = typeof(AdmissionIntakeSetupsController);
		controller.GetCustomAttributes(typeof(RouteAttribute), true).Cast<RouteAttribute>()
			.Single().Template.ShouldBe("api/student/enrollment/admissions/intake-setups");
		controller.GetMethod(nameof(AdmissionIntakeSetupsController.GetListAsync)).ShouldNotBeNull();
		controller.GetMethod(nameof(AdmissionIntakeSetupAppService.CreateAsync)).ShouldBeNull();
		controller.GetMethod(nameof(AdmissionIntakeSetupAppService.UpdateAsync)).ShouldBeNull();
		controller.GetMethod(nameof(AdmissionIntakeSetupsController.GetUsageAsync))!
			.GetCustomAttributes(typeof(HttpGetAttribute), true).Cast<HttpGetAttribute>()
			.Single().Template.ShouldBe("{id:guid}/usage");
		controller.GetMethod(nameof(AdmissionIntakeSetupAppService.ArchiveAsync)).ShouldBeNull();
		controller.GetMethod(nameof(AdmissionIntakeSetupAppService.RestoreAsync)).ShouldBeNull();
		typeof(AdmissionIntakeProfilesController).GetMethod(nameof(AdmissionIntakeProfileAppService.CreateAsync)).ShouldBeNull();
		typeof(AdmissionIntakeProfilesController).GetMethod(nameof(AdmissionIntakeProfileAppService.UpdateAsync)).ShouldBeNull();
	}

	[Fact]
	public void Controller_Should_Keep_Admission_Offering_Permissions()
	{
		AssertPolicy(nameof(AdmissionIntakeSetupsController.GetListAsync),
			ShikshaMitraSubmodulePermissions.Students.AdmissionOfferings.View);
		AssertPolicy(nameof(AdmissionIntakeSetupsController.GetUsageAsync),
			ShikshaMitraSubmodulePermissions.Students.AdmissionOfferings.View);
		foreach (var method in new[] { nameof(AdmissionIntakeSetupAppService.CreateAsync), nameof(AdmissionIntakeSetupAppService.UpdateAsync),
			nameof(AdmissionIntakeSetupAppService.ArchiveAsync), nameof(AdmissionIntakeSetupAppService.RestoreAsync) })
			typeof(AdmissionIntakeSetupAppService).GetMethod(method)!
				.GetCustomAttributes(typeof(AuthorizeAttribute), true).Cast<AuthorizeAttribute>()
				.ShouldContain(attribute => attribute.Policy == ShikshaMitraSubmodulePermissions.Students.AdmissionOfferings.Add);
	}

	[Fact]
	public void Setup_Contracts_Should_Keep_Existing_Offering_And_Public_Link_References()
	{
		typeof(AdmissionOfferingWriteDto).GetProperty("AdmissionIntakeSetupId").ShouldBeNull();
		typeof(CreateAdmissionPublicInquiryLinkDto).GetProperty("AdmissionIntakeSetupId").ShouldBeNull();
		typeof(AdmissionOfferingWriteDto).GetProperty("InquiryIntakeProfileId").ShouldNotBeNull();
		typeof(AdmissionOfferingWriteDto).GetProperty("CounsellorAssignmentProfileId").ShouldNotBeNull();
		typeof(CreateAdmissionPublicInquiryLinkDto).GetProperty("CounsellorAssignmentProfileId").ShouldNotBeNull();
	}

	private static void AssertPolicy(string methodName, string policy) =>
		typeof(AdmissionIntakeSetupsController).GetMethod(methodName)!
			.GetCustomAttributes(typeof(AuthorizeAttribute), true).Cast<AuthorizeAttribute>()
			.ShouldContain(attribute => attribute.Policy == policy);
}
