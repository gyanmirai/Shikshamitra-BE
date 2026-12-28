using System;
using Volo.Abp;

namespace ShikshaMitra.Students.Compliance;

public static class StudentSensitiveValue
{
	public static string? Mask(string? value)
	{
		if (string.IsNullOrWhiteSpace(value)) return null;
		return value.Length > 4 ? "********" + value[^4..] : "********";
	}

	public static bool IsMasked(string? value) =>
		value is { Length: 8 or 12 } && value.StartsWith("********", StringComparison.Ordinal);

	public static string? PreserveMasked(string? input, string? current)
	{
		if (!IsMasked(input)) return input;
		if (!string.Equals(input, Mask(current), StringComparison.Ordinal))
			throw new BusinessException("StudentCompliance:InvalidMaskedIdentifier");
		return current;
	}
}
