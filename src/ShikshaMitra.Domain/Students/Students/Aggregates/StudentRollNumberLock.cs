using System;
using Volo.Abp.Data;

namespace ShikshaMitra.Students;

public static class StudentRollNumberLock
{
	private const string LegacyKey = "IdentifierLocked:roll";

	private static string Key(Guid? yearId, Guid? divisionId) => $"{LegacyKey}:{yearId:N}:{divisionId:N}";

	public static bool IsLocked(ExtraPropertyDictionary properties, Guid? currentYearId, Guid? currentDivisionId,
		Guid? yearId, Guid? divisionId)
	{
		if (properties.TryGetValue(Key(yearId, divisionId), out var scoped))
			return bool.TryParse(scoped?.ToString(), out var locked) && locked;

		return currentYearId == yearId && currentDivisionId == divisionId &&
			properties.TryGetValue(LegacyKey, out var legacy) && bool.TryParse(legacy?.ToString(), out var legacyLocked) && legacyLocked;
	}

	// Anchor existing unscoped values before the student moves to another placement.
	public static void AnchorLegacy(ExtraPropertyDictionary properties, Guid? yearId, Guid? divisionId)
	{
		if (!properties.TryGetValue(LegacyKey, out var legacy)) return;
		var key = Key(yearId, divisionId);
		if (!properties.ContainsKey(key))
			properties[key] = bool.TryParse(legacy?.ToString(), out var locked) && locked;
		properties.Remove(LegacyKey);
	}

	public static void Set(ExtraPropertyDictionary properties, Guid? currentYearId, Guid? currentDivisionId,
		Guid? yearId, Guid? divisionId, bool locked)
	{
		AnchorLegacy(properties, currentYearId, currentDivisionId);
		properties[Key(yearId, divisionId)] = locked;
	}
}
