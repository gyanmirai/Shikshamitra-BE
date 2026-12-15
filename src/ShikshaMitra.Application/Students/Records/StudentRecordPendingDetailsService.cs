using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Entities;

namespace ShikshaMitra.Students.Records;

/// <summary>Projects outstanding editable Registration fields for eligible directory students.</summary>
[RemoteService(false)]
public class StudentRecordPendingDetailsService(StudentRecordRegistrationReader reader, StudentRecordsAccessService access,
	StudentRecordCustomDetailsService customDetails, StudentRecordFormProjection projection,
	AdmissionWorkflowConditionEvaluator evaluator, IPermissionChecker permissions) : ApplicationService, ITransientDependency
{
	internal async Task<Dictionary<Guid, int>> GetCountsAsync(IReadOnlyList<StudentDirectoryItemDto> page)
	{
		var studentIds = page.Where(row => row.Status == StudentLifeCycleStatusEnum.Enrolled).Select(row => row.StudentId).ToArray();
		if (studentIds.Length == 0 || !await CanCountAsync()) return [];
		var (candidates, lineage) = await reader.GetOfferingLayoutCandidatesAsync(studentIds);
		return await GetCandidateCountsAsync(candidates, lineage);
	}

	internal async Task<Dictionary<Guid, int>> GetCountsAsync(IQueryable<Student> population)
	{
		if (!await CanCountAsync()) return [];
		var studentIds = population.Where(student => student.Status == StudentLifeCycleStatusEnum.Enrolled).Select(student => student.Id);
		var (candidates, lineage) = await reader.GetOfferingLayoutCandidatesAsync(studentIds);
		return await GetCandidateCountsAsync(candidates, lineage);
	}

	private async Task<bool> CanCountAsync()
	{
		const string view = ShikshaMitraSubmodulePermissions.Students.Records_Changes.View;
		const string create = ShikshaMitraSubmodulePermissions.Students.Records_Changes.Create;
		var grants = await permissions.IsGrantedAsync([view, create]);
		return grants.Result.GetValueOrDefault(view) == PermissionGrantResult.Granted &&
			grants.Result.GetValueOrDefault(create) == PermissionGrantResult.Granted;
	}

	private async Task<Dictionary<Guid, int>> GetCandidateCountsAsync(IEnumerable<Guid> studentIds, IReadOnlyDictionary<Guid, Guid?> lineage)
	{
		var counts = new Dictionary<Guid, int>();
		foreach (var studentId in studentIds)
		{
			var count = await CountAsync(studentId, lineage);
			if (count > 0) counts.Add(studentId, count);
		}
		return counts;
	}

	private async Task<int> CountAsync(Guid studentId, IReadOnlyDictionary<Guid, Guid?> lineage)
	{
		using var profileRead = access.BeginProfileRead(studentId);
		var sections = CurrentUnitOfWork == null ? null : new StudentRecordSectionReadScope(studentId, CurrentTenant.Id, CurrentUser.Id, CurrentUnitOfWork);
		try
		{
			var record = await access.EnsureReadableAsync(studentId);
			if (record.Access != "Full" || record.Student.Status != StudentLifeCycleStatusEnum.Enrolled) return 0;
			var sources = await customDetails.ReadForFormAsync(studentId, sections: sections, layoutLineage: lineage);
			if (!sources.Any(source => source.OfferingLayout != null)) return 0;
			if (sections == null) await projection.PopulateAsync(studentId, sources, true);
			else await projection.PopulateAsync(studentId, sources, true, sections);
			return sources.Sum(source => CountPending(source, evaluator));
		}
		catch (EntityNotFoundException exception) when (exception.EntityType == typeof(Student)) { return 0; }
		catch (BusinessException exception) when (exception.Code is UserScopeErrorCodes.AccessDenied or
			"Students:Records:OnboardingIncomplete" or AdmissionFormInheritanceErrorCodes.IncompatibleSource)
		{
			// This directory row has no Registration profile the caller can complete.
			return 0;
		}
	}

	internal static int CountPending(StudentRecordRegistrationSourceDto source, AdmissionWorkflowConditionEvaluator evaluator)
	{
		if (source.Definition == null || source.Definition.Id == source.FormDefinitionId || source.FormEditableFieldCodes.Count == 0)
			return 0;
		var editable = source.FormEditableFieldCodes.Except(source.FormMaskedFieldCodes).ToHashSet(StringComparer.Ordinal);
		var values = source.CurrentValues;
		var formRules = RuleValues(values);
		var count = 0;
		foreach (var section in source.Definition.Sections.Where(section =>
			evaluator.EvaluateProfileRule(section.StepVisibilityRuleJson, formRules) && evaluator.EvaluateProfileRule(section.VisibilityRuleJson, formRules)))
		{
			var fields = section.Fields.Where(field => field.FieldType != AdmissionFormFieldType.Static).ToList();
			var required = fields.Where(field => editable.Contains(field.Code) && !field.ReadOnly &&
				!StudentRecordOfferingLayout.IsParentAttestation(field) && (field.Required || !string.IsNullOrEmpty(field.RequiredRuleJson))).ToList();
			if (!section.IsRepeatable)
			{
				count += MissingFields(required, values, formRules, evaluator);
				continue;
			}
			var entries = section.Fields.ToDictionary(field => field.Code, field => ReadEntries(values.GetValueOrDefault(field.Code)));
			var existingRows = fields.Select(field => entries[field.Code].Length).DefaultIfEmpty(0).Max();
			for (var index = 0; index < existingRows; index++)
			{
				var rowValues = new Dictionary<string, JsonElement>(values);
				foreach (var (code, cells) in entries)
					rowValues[code] = index < cells.Length ? cells[index] : default;
				count += MissingFields(required, rowValues, RuleValues(rowValues), evaluator);
			}
			var allRows = entries.Values.Select(cells => cells.Length).DefaultIfEmpty(0).Max();
			if (section.MinEntries > allRows && fields.Count > 0 && fields.All(field => editable.Contains(field.Code))) count++;
		}
		return count;
	}

	private static int MissingFields(List<AdmissionFormFieldDto> fields, IReadOnlyDictionary<string, JsonElement> values,
		IReadOnlyDictionary<string, string> rules, AdmissionWorkflowConditionEvaluator evaluator) => fields.Count(field =>
		evaluator.EvaluateProfileRule(field.VisibilityRuleJson, rules) &&
		(field.Required || evaluator.EvaluateProfileRule(field.RequiredRuleJson, rules)) &&
		!StudentRecordCustomDetailsService.HasStructuredValue(field.FieldType is AdmissionFormFieldType.MultiSelect or AdmissionFormFieldType.AddressGroup
			? Decode(values.GetValueOrDefault(field.Code)) : values.GetValueOrDefault(field.Code)));

	private static Dictionary<string, string> RuleValues(IReadOnlyDictionary<string, JsonElement> values) =>
		values.ToDictionary(item => item.Key, item => StudentRecordCustomDetailsService.Unwrap(item.Value), StringComparer.Ordinal);

	private static JsonElement[] ReadEntries(JsonElement value)
	{
		value = Decode(value);
		return value.ValueKind == JsonValueKind.Array ? value.EnumerateArray().ToArray() : [];
	}

	private static JsonElement Decode(JsonElement value)
	{
		if (value.ValueKind != JsonValueKind.String) return value;
		var text = value.GetString()?.Trim();
		if (string.IsNullOrEmpty(text) || text[0] is not ('[' or '{' or '"') && text is not ("true" or "false" or "null")) return value;
		try { return JsonSerializer.Deserialize<JsonElement>(text); }
		catch (JsonException) { return value; }
	}
}
