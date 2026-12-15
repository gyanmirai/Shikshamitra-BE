using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Finance.Fees.Settings.Dtos;
using ShikshaMitra.HttpApi.Controllers.Finance.Fees.Settings;
using Shouldly;
using Xunit;

namespace ShikshaMitra.Finance.Fees.Settings;

public class ChargeCategoryApiContract_Tests
{
	[Fact]
	public void Approval_configuration_defaults_to_required_and_allows_explicit_false()
	{
		new CreateChargeCategoryRequest().IsApprovalRequired.ShouldBeTrue();
		new CreateChargeCategoryRequest { IsApprovalRequired = false }.IsApprovalRequired.ShouldBeFalse();
		new UpdateChargeCategoryRequest().IsApprovalRequired.ShouldBeNull();
		new UpdateChargeCategoryRequest { IsApprovalRequired = false }.IsApprovalRequired.ShouldBe(false);
	}

	[Fact]
	public void Status_route_supports_put_and_patch_with_change_status_permission()
	{
		var method = typeof(ChargeCategoryController)
			.GetMethod(nameof(ChargeCategoryController.UpdateStatusAsync))!;

		method.GetCustomAttributes<HttpPutAttribute>()
			.Single().Template.ShouldBe("{chargeCategoryId}/status");
		method.GetCustomAttributes<HttpPatchAttribute>()
			.Single().Template.ShouldBe("{chargeCategoryId}/status");
		method.GetCustomAttributes<AuthorizeAttribute>()
			.Single().Policy.ShouldBe(
				ShikshaMitraSubmodulePermissions.Finance.Fees_Settings_ChargeCategory.ChangeStatus);
	}

	[Fact]
	public void List_route_exposes_the_optional_active_filter()
	{
		var parameter = typeof(ChargeCategoryController)
			.GetMethod(nameof(ChargeCategoryController.GetListAsync))!
			.GetParameters()
			.Single(item => item.Name == "isActive");

		parameter.ParameterType.ShouldBe(typeof(bool?));
		parameter.HasDefaultValue.ShouldBeTrue();
		parameter.DefaultValue.ShouldBeNull();
	}

	[Fact]
	public void Lifecycle_preflight_keeps_the_usage_route_and_authorizes_through_the_service()
	{
		var method = typeof(ChargeCategoryController).GetMethod("GetUsageAsync");
		method.ShouldNotBeNull();
		method.GetCustomAttribute<HttpGetAttribute>()!.Template.ShouldBe("{chargeCategoryId:guid}/usage");
		var authorization = method.GetCustomAttribute<AuthorizeAttribute>();
		authorization.ShouldNotBeNull();
		authorization.Policy.ShouldBeNull();
	}

	[Fact]
	public void Status_reason_accepts_any_non_empty_length()
	{
		var reasonProperty = typeof(UpdateChargeCategoryStatusRequest)
			.GetProperty(nameof(UpdateChargeCategoryStatusRequest.Reason))!;

		reasonProperty.GetCustomAttribute<MinLengthAttribute>().ShouldBeNull();
		reasonProperty.GetCustomAttribute<MaxLengthAttribute>()!.Length.ShouldBe(500);
	}
}
