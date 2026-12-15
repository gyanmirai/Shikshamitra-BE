using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public class AdmissionEligibilityFormCompatibility(IRepository<AdmissionFormDefinition, Guid> forms, IRepository<AdmissionFormFieldDefinition, Guid> fields) : ITransientDependency
{
	public async Task<bool> IsCompatibleAsync(AdmissionEligibilityCriterion criterion, Guid capturedFormId, Guid? previewId = null)
	{
		if (criterion.FormDefinitionId is not Guid configuredId) return false;
		if (configuredId == capturedFormId) return true;
		var source = await forms.FindAsync(configuredId);
		var selected = await forms.FindAsync(capturedFormId);
		if (source == null || selected == null || !AdmissionFormVersionFamilyService.AreSuccessiveVersions(source, selected, previewId)) return false;
		var definitions = await fields.GetListAsync(field => field.FormDefinitionId == configuredId || field.FormDefinitionId == capturedFormId);
		string Key(AdmissionFormFieldDefinition field) => criterion.Kind + "." +
			(criterion.Kind == "inquiry" && !string.IsNullOrEmpty(field.BindingKey) ? field.BindingKey : field.Code);
		var byKey = definitions.ToLookup(Key, StringComparer.OrdinalIgnoreCase);
		foreach (var key in AdmissionDocumentCondition.GetFields(criterion.ConditionJson))
		{
			var oldFields = byKey[key].Where(field => field.FormDefinitionId == configuredId).ToList();
			var newFields = byKey[key].Where(field => field.FormDefinitionId == capturedFormId).ToList();
			if (oldFields.Count != 1 || newFields.Count != 1) return false;
			var before = oldFields[0];
			var after = newFields[0];
			if (before.FieldType != after.FieldType || before.BindingType != after.BindingType ||
				!string.Equals(AdmissionFormInheritanceMetadataStore.Identity(source, before),
					AdmissionFormInheritanceMetadataStore.Identity(selected, after), StringComparison.OrdinalIgnoreCase) ||
				!PreservesChoices(before.OptionsJson, after.OptionsJson)) return false;
		}
		return true;
	}

	private static bool PreservesChoices(string? before, string? after)
	{
		if (before == after || string.IsNullOrWhiteSpace(before)) return true;
		if (string.IsNullOrWhiteSpace(after)) return false;
		try
		{
			static HashSet<string> Values(JsonElement options) => options.EnumerateArray().Select(option =>
				option.ValueKind == JsonValueKind.Object && option.TryGetProperty("value", out var value)
					? value.ToString() : option.ToString()).ToHashSet(StringComparer.Ordinal);
			using var original = JsonDocument.Parse(before);
			using var updated = JsonDocument.Parse(after);
			return original.RootElement.ValueKind == JsonValueKind.Array && updated.RootElement.ValueKind == JsonValueKind.Array &&
				Values(original.RootElement).IsSubsetOf(Values(updated.RootElement));
		}
		catch (JsonException) { return false; }
	}
}
