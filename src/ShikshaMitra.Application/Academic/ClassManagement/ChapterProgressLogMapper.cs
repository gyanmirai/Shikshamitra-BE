using System;
using System.Collections.Generic;
using System.Linq;
using ShikshaMitra.Academic.Syllabus;

namespace ShikshaMitra.Academic.ClassManagement.ChapterProgress;

internal static class ChapterProgressLogMapper
{
	internal static ChapterProgressLogDto Map(ChapterProgressLog log)
	{
		var fields = ParseProgressLogFields(log.ChangedByName);
		var changedByName = fields.TryGetValue("actor", out var actor) ? actor : log.ChangedByName;
		var previousProgress = TryParseInt(fields, "Previous");
		var newProgress = TryParseInt(fields, "New") ?? log.Progress;

		if (!previousProgress.HasValue && fields.TryGetValue("legacyChange", out var legacyChange))
		{
			var parts = legacyChange.Split("->", StringSplitOptions.TrimEntries);
			if (parts.Length == 2)
			{
				previousProgress = ParsePercentage(parts[0]);
				newProgress = ParsePercentage(parts[1]) ?? log.Progress;
			}
		}

		return new ChapterProgressLogDto
		{
			ChangedByName = changedByName,
			Progress = newProgress,
			PreviousProgress = previousProgress,
			ChangeAmount = previousProgress.HasValue ? newProgress - previousProgress.Value : 0,
			Description = fields.TryGetValue("Reason", out var reason) ? reason : null,
			Status = fields.TryGetValue("Status", out var status) ? status : null,
			DelayReason = fields.TryGetValue("Delay", out var delay) ? delay : null,
			RevisedEndDate = fields.TryGetValue("Revised", out var revised) && DateTime.TryParse(revised, out var revisedEndDate)
				? revisedEndDate
				: null,
			ChangedAt = log.CreationTime
		};
	}

	private static Dictionary<string, string> ParseProgressLogFields(string? summary)
	{
		var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		if (string.IsNullOrWhiteSpace(summary))
		{
			return result;
		}

		var parts = summary.Split('|', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
		if (parts.Length == 0)
		{
			return result;
		}

		result["actor"] = parts[0];

		foreach (var part in parts.Skip(1))
		{
			var separatorIndex = part.IndexOf(':');
			if (separatorIndex > 0)
			{
				result[part[..separatorIndex].Trim()] = part[(separatorIndex + 1)..].Trim();
				continue;
			}

			if (part.Contains("->", StringComparison.OrdinalIgnoreCase))
			{
				result["legacyChange"] = part;
			}
		}

		return result;
	}

	private static int? TryParseInt(IReadOnlyDictionary<string, string> fields, string key)
	{
		return fields.TryGetValue(key, out var value) && int.TryParse(value, out var parsed)
			? parsed
			: null;
	}

	private static int? ParsePercentage(string value)
	{
		var normalized = value.Replace("%", string.Empty).Trim();
		return int.TryParse(normalized, out var parsed) ? parsed : null;
	}
}
