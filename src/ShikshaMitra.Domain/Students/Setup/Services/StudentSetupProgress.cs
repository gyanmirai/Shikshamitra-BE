using System;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using ShikshaMitra.TenantSettings.AcademicYears;
using Volo.Abp;
using Volo.Abp.Data;

namespace ShikshaMitra.Students.Setup;

public static class StudentSetupProgress
{
	public const string Property = "StudentSetupGuideProgressV1";
	public sealed class Document
	{
		[JsonRequired]
		public int Version { get; set; } = 1;
		[JsonRequired]
		public string CurrentStageKey { get; set; } = "welcome";
		[JsonRequired]
		public string? CurrentSettingKey { get; set; }
		[JsonRequired]
		public string[] DeferredSettingKeys { get; set; } = [];
		[JsonRequired]
		public DateTime? ReviewedAt { get; set; }
		[JsonRequired]
		public Guid? ReviewedBy { get; set; }
	}

	public static Document Read(AcademicYear year)
	{
		if (!year.ExtraProperties.TryGetValue(Property, out var value)) return new();
		if (value is not string json || json.Length > 4096) throw new BusinessException(StudentSetupKeys.InvalidStoredState);
		try
		{
			var document = JsonSerializer.Deserialize<Document>(json);
			if (document != null && document.Version == 1 &&
				document.ReviewedAt.HasValue == document.ReviewedBy.HasValue && document.ReviewedBy != Guid.Empty)
			{
				// Older saved guides may point to the retired Records Policy setting.
				// Preserve their stage, unrelated deferred keys and completed review.
				if (document.CurrentStageKey == "records" && document.CurrentSettingKey == "records-policy")
					document.CurrentSettingKey = null;
				if (document.DeferredSettingKeys != null && document.DeferredSettingKeys.Count(key => key == "records-policy") == 1)
					document.DeferredSettingKeys = document.DeferredSettingKeys.Where(key => key != "records-policy").ToArray();
				if (IsValid(document.CurrentStageKey, document.CurrentSettingKey, document.DeferredSettingKeys)) return document;
			}
		}
		catch (JsonException) { }
		throw new BusinessException(StudentSetupKeys.InvalidStoredState);
	}

	public static bool IsValid(string? stage, string? setting, string[]? deferred) =>
		StudentSetupKeys.IsStage(stage) && (setting == null || StudentSetupKeys.SettingStages.TryGetValue(setting, out var owner) && owner == stage) &&
		deferred != null && deferred.Length <= StudentSetupKeys.SettingCount && deferred.Distinct(StringComparer.Ordinal).Count() == deferred.Length &&
		deferred.All(key => key != null && StudentSetupKeys.SettingStages.ContainsKey(key));

	public static void Save(AcademicYear year, string stage, string? setting, string[] deferred, bool finishReview, Guid actorId, DateTime now)
	{
		if (!IsValid(stage, setting, deferred) || actorId == Guid.Empty || finishReview && stage != "review")
			throw new BusinessException(StudentSetupKeys.Invalid);
		var document = Read(year);
		if (document.CurrentStageKey != stage || document.CurrentSettingKey != setting ||
			!document.DeferredSettingKeys.Order(StringComparer.Ordinal).SequenceEqual(deferred.Order(StringComparer.Ordinal)))
		{
			document.ReviewedAt = null;
			document.ReviewedBy = null;
		}
		document.CurrentStageKey = stage;
		document.CurrentSettingKey = setting;
		document.DeferredSettingKeys = deferred;
		if (finishReview) { document.ReviewedAt ??= now; document.ReviewedBy ??= actorId; }
		year.SetProperty(Property, JsonSerializer.Serialize(document));
	}
}
