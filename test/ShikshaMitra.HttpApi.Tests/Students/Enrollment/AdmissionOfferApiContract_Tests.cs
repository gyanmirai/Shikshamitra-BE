using System.Linq;
using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using Shouldly;
using Xunit;
using Permissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Students.AdmissionOffers;

namespace ShikshaMitra.HttpApi.Tests.Students.Enrollment;

public class AdmissionOfferApiContract_Tests
{
	[Theory]
	[InlineData(nameof(AdmissionOfferAppService.GetAsync), Permissions.View)]
	[InlineData(nameof(AdmissionOfferAppService.IssueAsync), Permissions.Issue)]
	[InlineData(nameof(AdmissionOfferAppService.RespondAsync), Permissions.Respond)]
	[InlineData(nameof(AdmissionOfferAppService.ExtendAsync), Permissions.Extend)]
	[InlineData(nameof(AdmissionOfferAppService.WithdrawAsync), Permissions.Withdraw)]
	[InlineData(nameof(AdmissionOfferAppService.ReissueAsync), Permissions.Reissue)]
	public void Internal_offer_contracts_retain_distinct_permissions(string method, string permission)
	{
		foreach (var boundary in new[]
		{
			typeof(IAdmissionOfferAppService), typeof(AdmissionOfferAppService)
		})
			boundary.GetMethod(method)!.GetCustomAttributes<AuthorizeAttribute>()
				.Select(item => item.Policy).ShouldContain(permission);
	}

	[Fact]
	public void Retired_offer_routes_are_removed_while_existing_evidence_contracts_are_preserved()
	{
		typeof(AdmissionPaymentsController).Assembly.GetType("ShikshaMitra.Students.StudentEnrollments.Admissions.AdmissionOffersController").ShouldBeNull();
		typeof(AdmissionApplicationStageDto).GetProperty("OfferStageEnabled")!.PropertyType.ShouldBe(typeof(bool));
		typeof(AdmissionOfferStageDto).GetProperty(nameof(AdmissionOfferStageDto.Events)).ShouldNotBeNull();
		typeof(RespondAdmissionOfferDto).GetProperty(nameof(RespondAdmissionOfferDto.IdempotencyKey)).ShouldNotBeNull();
		var metadata = AdmissionWorkflowStageTypeRegistry.Find(AdmissionWorkflowStageType.Offer)!;
		metadata.IsRuntimeReady.ShouldBeFalse(); metadata.IsSelectable.ShouldBeFalse(); metadata.IsDeprecated.ShouldBeTrue();
		metadata.SupportedConfiguration.ShouldContain("offer");
	}
}
