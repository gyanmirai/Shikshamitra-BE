using System;
using System.ComponentModel.DataAnnotations;
using ShikshaMitra.HR.Payroll.Settings;
using Volo.Abp.Validation;

namespace ShikshaMitra.Mappers.HR.Payroll;

internal static class PayrollComponentMapping
{
    internal static CalculationType ParseCalculationType(string calculationType)
    {
        var normalized = (calculationType ?? string.Empty).Trim().ToUpperInvariant();
        return normalized switch
        {
            "AMOUNT" => CalculationType.Amount,
            "PERCENTAGE" => CalculationType.Percentage,
            _ => throw CreateValidationException(
                "calculationType",
                $"calculationType must be AMOUNT or PERCENTAGE, got: '{calculationType}'.")
        };
    }

    internal static AbpValidationException CreateValidationException(string memberName, string message)
    {
        return new AbpValidationException("Validation failed", [new ValidationResult(message, [memberName])]);
    }

    internal static ComponentDependency InferDependency(CalculationType calculationType, string calculationBase, Guid? selectedComponentId)
    {
        if (calculationType == CalculationType.Percentage && string.Equals(calculationBase, "GROSS", StringComparison.OrdinalIgnoreCase))
            return ComponentDependency.Gross;

        if (calculationType == CalculationType.Percentage && selectedComponentId.HasValue)
            return ComponentDependency.CustomComponent;

        return ComponentDependency.None;
    }

    internal static PayrollComponentApplyMode ParseApplyMode(string? applyMode)
    {
        if (string.IsNullOrWhiteSpace(applyMode))
            return PayrollComponentApplyMode.SyncedOnly;

        return Enum.TryParse<PayrollComponentApplyMode>(applyMode, ignoreCase: true, out var parsed)
            ? parsed
            : PayrollComponentApplyMode.SyncedOnly;
    }
}
