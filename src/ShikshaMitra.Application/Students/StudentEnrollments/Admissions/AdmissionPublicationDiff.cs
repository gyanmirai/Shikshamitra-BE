using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

internal static class AdmissionPublicationDiff
{
	private sealed record Item(string Label, JsonElement Details, string? Summary = null);
	private static readonly JsonSerializerOptions JsonOptions = new()
	{
		Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
	};

	public static List<AdmissionPublicationChangeDto> Form(AdmissionFormDto before, AdmissionFormDto after) =>
		Compare(FormItems(before), FormItems(after));

	private static Dictionary<string, Item> FormItems(AdmissionFormDto form)
	{
		var items = new Dictionary<string, Item>(StringComparer.OrdinalIgnoreCase);
		void Add(string key, string label, object details, string? summary = null) =>
			items[key] = new(label, JsonSerializer.SerializeToElement(details, JsonOptions), summary);
		Add("form", "Form", new { form.Name, form.Description, form.Purpose, form.LayoutType, form.FieldsPerRow, form.DefaultLanguage,
			form.SupportedLanguages, form.CoreFieldPolicyVersion, PrintSettings = AdmissionFormMetadataStore.NormalizePrintSettings(form.PrintSettings),
			Inheritance = AdmissionFormVersionComparer.InheritanceBehavior(form.Inheritance) });
		var steps = AdmissionFormVersionComparer.StepMemberships(form);
		foreach (var section in form.Sections)
		{
			Add("section:" + section.Code, section.Name, new { section.Name, section.IsRepeatable, section.MinEntries, section.MaxEntries,
				Layout = AdmissionFormVersionComparer.SectionBehavior(section, steps[section.Code]) });
			foreach (var field in section.Fields)
				Add("field:" + (field.FieldIdentity ?? field.Code), field.Label, new { Section = section.Code, field.Code,
					Question = AdmissionFormVersionComparer.FieldBehavior(field) },
					$"{Humanize(field.FieldType.ToString())} · {(field.Required ? "Required" : "Optional")}");
		}
		return items;
	}

	public static List<AdmissionPublicationChangeDto> Workflow(JsonElement before, JsonElement after) => Compare(WorkflowItems(before), WorkflowItems(after));

	private static Dictionary<string, Item> WorkflowItems(JsonElement workflow)
	{
		var items = new Dictionary<string, Item>(StringComparer.OrdinalIgnoreCase);
		foreach (var property in workflow.EnumerateObject())
		{
			if (property.Name == "Stages")
				foreach (var stage in property.Value.EnumerateArray())
					items.Add("stage:" + stage.GetProperty("Code").GetString(), new(stage.GetProperty("Name").GetString()!, stage));
			else if (property.Name == "Transitions")
				foreach (var route in property.Value.EnumerateArray())
				{
					var name = route.GetProperty("From") + " → " + route.GetProperty("To");
					// Multiple conditional transitions may lead to the same destination.
					var key = "route:" + name;
					var suffix = 1;
					while (items.ContainsKey(key)) key = "route:" + name + ":" + ++suffix;
					items.Add(key, new(name, route));
				}
			else items.Add(property.Name, new(Humanize(property.Name), property.Value));
		}
		return items;
	}

	private static List<AdmissionPublicationChangeDto> Compare(Dictionary<string, Item> before, Dictionary<string, Item> after)
	{
		var result = new List<AdmissionPublicationChangeDto>();
		foreach (var key in before.Keys.Union(after.Keys, StringComparer.OrdinalIgnoreCase).OrderBy(key => key, StringComparer.Ordinal))
		{
			var oldItem = before.GetValueOrDefault(key);
			var newItem = after.GetValueOrDefault(key);
			if (oldItem == null) result.Add(new(newItem!.Label, "added", null, newItem.Summary ?? newItem.Label));
			else if (newItem == null) result.Add(new(oldItem.Label, "removed", oldItem.Summary ?? oldItem.Label, null));
			else AddChanges(newItem.Label, oldItem.Details, newItem.Details, result);
		}
		return result;
	}

	private static void AddChanges(string label, JsonElement? before, JsonElement? after, List<AdmissionPublicationChangeDto> result)
	{
		if (JsonNode.DeepEquals(before.HasValue ? JsonSerializer.SerializeToNode(before.Value) : null,
			after.HasValue ? JsonSerializer.SerializeToNode(after.Value) : null)) return;
		if (before?.ValueKind == JsonValueKind.Object && after?.ValueKind == JsonValueKind.Object)
		{
			foreach (var key in before.Value.EnumerateObject().Select(property => property.Name)
				.Union(after.Value.EnumerateObject().Select(property => property.Name)).OrderBy(key => key, StringComparer.Ordinal))
				AddChanges(key is "Question" or "Layout" ? label : label + " · " + Humanize(key),
					before.Value.TryGetProperty(key, out var oldValue) ? oldValue : null,
					after.Value.TryGetProperty(key, out var newValue) ? newValue : null, result);
		}
		else result.Add(new(label, "changed", Display(before), Display(after)));
	}

	private static string? Display(JsonElement? value) => value?.ValueKind switch
	{
		null or JsonValueKind.Null => null,
		JsonValueKind.True => "Yes",
		JsonValueKind.False => "No",
		_ => value.Value.ToString()
	};

	private static string Humanize(string name) => System.Text.RegularExpressions.Regex.Replace(name, "(?<=[a-z])(?=[A-Z])", " ");
}
