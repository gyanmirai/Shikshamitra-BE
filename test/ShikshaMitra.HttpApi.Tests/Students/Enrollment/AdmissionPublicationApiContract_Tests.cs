using System;
using System.Linq;
using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using Shouldly;
using Xunit;

namespace ShikshaMitra.HttpApi.Tests.Students.Enrollment;

public class AdmissionPublicationApiContract_Tests
{
	[Theory]
	[InlineData(typeof(AdmissionFormsController), typeof(AdmissionFormAppService), ShikshaMitraSubmodulePermissions.Students.AdmissionForms.Publish)]
	[InlineData(typeof(AdmissionWorkflowsController), typeof(AdmissionWorkflowAppService), ShikshaMitraSubmodulePermissions.Students.AdmissionWorkflows.Publish)]
	public void Review_and_apply_use_the_owning_publication_grant_at_both_boundaries(Type controller, Type service, string permission)
	{
		foreach (var method in new[] { nameof(AdmissionFormsController.GetPublicationImpactAsync), nameof(AdmissionFormsController.ApplyVersionAsync) })
		{
			foreach (var boundary in new[] { controller, service })
				boundary.GetMethod(method)!.GetCustomAttributes<AuthorizeAttribute>().Select(attribute => attribute.Policy).ShouldContain(permission);
		}
		var preview = controller.GetMethod(nameof(AdmissionFormsController.GetPublicationImpactAsync))!;
		preview.GetCustomAttribute<HttpGetAttribute>()!.Template.ShouldBe("{id:guid}/publication-impact");
		var apply = controller.GetMethod(nameof(AdmissionFormsController.ApplyVersionAsync))!;
		apply.GetCustomAttribute<HttpPostAttribute>()!.Template.ShouldBe("{id:guid}/apply-version");
		apply.GetParameters().Last().ParameterType.ShouldBe(typeof(ApplyAdmissionVersionDto));
	}
}
