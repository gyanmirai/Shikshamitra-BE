using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

internal static class AdmissionWorkflowVersionComparer
{
	// Versions have different row IDs. Compare the saved definition and identify route endpoints by stage code.
	public static JsonElement ToDefinition(
		AdmissionWorkflowDefinition workflow,
		IReadOnlyCollection<AdmissionWorkflowStageDefinition> stages,
		IReadOnlyCollection<AdmissionWorkflowTransitionDefinition> transitions)
	{
		var stageCodes = stages.ToDictionary(stage => stage.Id, stage => stage.Code);
		return JsonSerializer.SerializeToElement(new
		{
			workflow.Name,
			workflow.Description,
			workflow.DefaultInquiryFormDefinitionId,
			Stages = stages.OrderBy(stage => stage.Code, StringComparer.Ordinal).Select(stage => new
			{
				stage.Code, stage.Name, stage.Description, StageType = stage.StageType.ToString(), stage.DisplayOrder,
				stage.IsRequired, stage.AllowManualSkip, stage.IsEntryStage, stage.IsTerminalStage,
				Configuration = ReadJson(stage.ConfigurationJson)
			}),
			Transitions = transitions.Select(transition => new
			{
				From = stageCodes.GetValueOrDefault(transition.FromStageId),
				To = stageCodes.GetValueOrDefault(transition.ToStageId),
				transition.Priority, transition.IsDefault,
				Condition = ReadJson(transition.ConditionRuleJson)
			}).OrderBy(transition => transition.From, StringComparer.Ordinal)
				.ThenBy(transition => transition.To, StringComparer.Ordinal)
		});
	}

	private static JsonElement? ReadJson(string? value)
	{
		if (string.IsNullOrWhiteSpace(value)) return null;
		try { return JsonSerializer.Deserialize<JsonElement>(value); }
		catch (JsonException) { return JsonSerializer.SerializeToElement(value.Trim()); }
	}
}
