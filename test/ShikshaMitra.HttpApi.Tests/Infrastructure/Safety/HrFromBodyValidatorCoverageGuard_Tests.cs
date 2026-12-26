using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Reflection;
using FluentValidation;
using Microsoft.AspNetCore.Mvc;
using ShikshaMitra.Controllers.HR.Dashboard;
using ShikshaMitra.Controllers.HR.Payroll;
using ShikshaMitra.HR.Notifications;
using ShikshaMitra.HR.Payroll.Compensation;
using ShikshaMitra.Infrastructure.Traits;
using Shouldly;
using Xunit;

namespace ShikshaMitra.Infrastructure.Safety;

[Collection(ApiTestCollection.Name)]
[TestModule(TestTraits.Modules.HR)]
public class HrFromBodyValidatorCoverageGuard_Tests
{
	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public void Hr_FromBody_Request_Types_Should_Have_Validation_Coverage()
	{
		var fromBodyTypes = GetFromBodyTypes();
		var validatorTargets = GetValidatorTargets();

		var validatedInService = new HashSet<Type>
		{
			// The service checks the current stamp and confirmation after the idempotent archive return.
			// Covered by Archive_requires_confirmation_rechecks_live_dependencies_and_preserves_history.
			typeof(ArchiveEsiPolicyDto),
			// Preview and apply share service input validation and its typed business error.
			// Covered by Protection_migration_preview_rejects_invalid_shape_with_business_error.
			typeof(PreviewProtectionMigrationDto),
			// The service rejects missing, empty, repeated or unsupported choices with its typed business error.
			// Covered by Batch_initializes_once_and_never_applies_part_of_a_stale_or_malformed_request.
			typeof(SaveHrNotificationSettingsDto),
			// The service requires a retry token that fits the stored stamp and decides which sources can retry.
			// Covered by History_combines_only_school_deliveries_and_retries_a_rejection_once.
			typeof(HrDeliveryRetry),
			// The service rejects an empty request ID; a missing one fails JSON binding.
			// Covered by Test_email_uses_only_the_verified_operator_and_never_repeats_a_claim.
			typeof(HrTestEmailInput)
		};

		var missing = fromBodyTypes
			.Where(t =>
				!validatorTargets.Contains(t) &&
				!HasDeclarativeValidation(t) &&
				!validatedInService.Contains(t))
			.Select(type => type.FullName ?? type.Name)
			.OrderBy(name => name, StringComparer.Ordinal)
			.ToList();

		missing.ShouldBeEmpty();
	}

	private static IEnumerable<Type> GetFromBodyTypes() =>
		typeof(HRDashboardController).Assembly.GetTypes()
			.Where(type => type.Namespace?.StartsWith("ShikshaMitra.Controllers.HR.", StringComparison.Ordinal) == true ||
				type.Namespace?.StartsWith("ShikshaMitra.HttpApi.Controllers.HR.", StringComparison.Ordinal) == true)
			.SelectMany(type => type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
			.SelectMany(method => method.GetParameters())
			.Where(parameter => parameter.IsDefined(typeof(FromBodyAttribute)))
			.Select(parameter => GetRequestType(parameter.ParameterType))
			.Distinct();

	private static Type GetRequestType(Type type) =>
		type.GetElementType() ?? (type.GenericTypeArguments is [var item] ? item : type);

	private static bool HasDeclarativeValidation(Type type) =>
		typeof(IValidatableObject).IsAssignableFrom(type) ||
		type.IsDefined(typeof(ValidationAttribute), inherit: true) ||
		type.GetProperties().Any(property => property.IsDefined(typeof(ValidationAttribute), inherit: true)) ||
		type.GetConstructors().SelectMany(constructor => constructor.GetParameters())
			.Any(parameter => parameter.IsDefined(typeof(ValidationAttribute)));

	private static HashSet<Type> GetValidatorTargets() =>
		new[] { typeof(PreviewProtectionMigrationDto).Assembly, typeof(HRDashboardController).Assembly }
			.SelectMany(assembly => assembly.GetTypes())
			.Where(type => !type.IsAbstract && !type.ContainsGenericParameters)
			.SelectMany(type => type.GetInterfaces())
			.Where(type => type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IValidator<>))
			.Select(type => type.GenericTypeArguments[0])
			.ToHashSet();
}
