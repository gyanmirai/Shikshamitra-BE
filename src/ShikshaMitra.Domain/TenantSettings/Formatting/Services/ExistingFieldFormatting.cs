using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using ShikshaMitra.TenantSettings.AcademicSetups.Formatting;
using Volo.Abp.Validation;

namespace ShikshaMitra.TenantSettings.Formatting;

internal static class ExistingFieldFormatting
{
	internal static string Required(string value, AcademicTextCase mode, string field, int maxLength)
	{
		var formatted = AcademicNameFormatter.Format(value, mode);
		if (string.IsNullOrWhiteSpace(formatted) || formatted.Length > maxLength)
			throw new AbpValidationException([new ValidationResult(
				$"The formatting would make an existing {field} empty or longer than {maxLength} characters.")]);
		return formatted;
	}

	internal static (T Record, string Before, string After)[] PlanNames<T>(
		IEnumerable<T> records, Func<T, Guid> parentId, Func<T, string> name, Func<string, string> format, string field)
	{
		var changes = records.Select(record =>
		{
			var before = name(record);
			return (Record: record, Before: before, After: format(before));
		}).ToArray();

		var collisions = changes.GroupBy(change => (parentId(change.Record), Name: NameKey(change.After)));
		foreach (var group in collisions)
		{
			if (group.Select(change => NameKey(change.Before)).Distinct(StringComparer.Ordinal).Skip(1).Any())
				throw new AbpValidationException([new ValidationResult(
					$"The formatting would give multiple records the same {field}, “{group.First().After}”. Rename one of them before applying this rule.")]);
		}
		return changes.Where(change => change.Before != change.After).ToArray();
	}

	internal static string NameKey(string name) => name.Trim().ToUpperInvariant();
}
