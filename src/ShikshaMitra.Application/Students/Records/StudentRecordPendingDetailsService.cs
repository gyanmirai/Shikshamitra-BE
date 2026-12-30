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
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Students.Records;

/// <summary>Projects outstanding editable Registration fields for eligible directory students.</summary>
[RemoteService(false)]
public class StudentRecordPendingDetailsService(StudentRecordRegistrationReader reader, IPermissionChecker permissions)
	: ApplicationService, ITransientDependency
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

	private async Task<Dictionary<Guid, int>> GetCandidateCountsAsync(HashSet<Guid> studentIds, IReadOnlyDictionary<Guid, Guid?> lineage)
	{
		if (studentIds.Count == 0) return [];
		// Only a newer related layout needs the profile, section and field evaluators.
		var access = LazyServiceProvider.LazyGetRequiredService<StudentRecordsAccessService>();
		var students = LazyServiceProvider.LazyGetRequiredService<IStudentRepository>();
		var scopes = LazyServiceProvider.LazyGetRequiredService<IUserScopeAccessService>();
		var profiles = LazyServiceProvider.LazyGetRequiredService<IRepository<StudentRecordCustomProfile, Guid>>();
		var projection = LazyServiceProvider.LazyGetRequiredService<StudentRecordFormProjection>();
		var currentRules = LazyServiceProvider.LazyGetRequiredService<StudentRecordCurrentRuleReader>();
		var evaluator = LazyServiceProvider.LazyGetRequiredService<AdmissionWorkflowConditionEvaluator>();
		using var read = StudentProfileReadContext.BeginActorRead(CurrentUnitOfWork, CurrentTenant.Id, CurrentUser.Id);
		await access.EnsureActiveActorAsync();
		var roles = await access.GetDatabaseRoleNamesAsync();
		var compliance = await permissions.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Students.IdentityCompliance.View);
		var scope = await scopes.GetCurrentUserScopeAsync();
		// Registration sources require a non-cancelled case linked to its enrollment. Recheck this full-access
		// branch of EnsureReadableAsync, the current placement and the source enrollment scope independently.
		var eligible = await access.GetOnboardingEligibleStudentIdsAsync();
		var enrolled = (await students.GetQueryableWithoutAutoIncludesAsync()).Where(student =>
			student.TenantId == CurrentTenant.Id && student.Status == StudentLifeCycleStatusEnum.Enrolled && eligible.Contains(student.Id));
		var counts = new Dictionary<Guid, int>();
		foreach (var batch in studentIds.Chunk(100))
		{
			var records = await AsyncExecuter.ToListAsync(enrolled.Where(student => Enumerable.Contains(batch, student.Id)));
			var allowed = records.Where(student => StudentRecordScope.HasAccess(student, scope)).ToDictionary(student => student.Id);
			if (allowed.Count == 0) continue;
			var ids = allowed.Keys.ToArray();
			var registrations = await reader.ReadPendingAsync(ids, lineage);
			var stored = (await profiles.GetListAsync(item => item.TenantId == CurrentTenant.Id &&
				Enumerable.Contains(ids, item.StudentId))).ToDictionary(item => item.StudentId);
			var sections = new Dictionary<Guid, StudentRecordSectionReadScope>();
			if (CurrentUnitOfWork != null)
			{
				foreach (var (studentId, registration) in registrations)
				{
					var policy = (await access.ReadPolicyAsync(studentId, allowed[studentId].AcademicYearId)).Policy;
					if (StudentRecordVisibility.IsMasked(policy, "general", roles)) continue;
					foreach (var source in registration.Sources)
					{
						if (!StudentRecordCurrentRuleReader.NeedsBasicGeneral(source.Definition) &&
							!StudentRecordCurrentRuleReader.NeedsBasicGeneral(source.OfferingLayout)) continue;
						var sourcePolicy = (await access.ReadPolicyAsync(studentId, source.AcademicYearId)).Policy;
						if (StudentRecordVisibility.IsMasked(sourcePolicy, "general", roles)) continue;
						sections[studentId] = new(studentId, CurrentTenant.Id, CurrentUser.Id, CurrentUnitOfWork);
						break;
					}
				}
				await currentRules.PrimeBasicGeneralAsync(sections);
			}
			foreach (var (studentId, registration) in registrations)
			{
				var sectionScope = CurrentUnitOfWork == null ? null : sections.GetValueOrDefault(studentId) ??
					new StudentRecordSectionReadScope(studentId, CurrentTenant.Id, CurrentUser.Id, CurrentUnitOfWork);
				try
				{
					var policy = await access.ReadPolicyAsync(studentId, allowed[studentId].AcademicYearId);
					var profile = stored.GetValueOrDefault(studentId);
					StudentRecordCustomDetailsService.PopulateCurrentValues(registration.Sources, profile);
					await projection.PopulateStaffAsync(studentId, registration.Sources, true, compliance, true, policy.Policy, roles,
						registration.BaselineReadable, registration.SourceYears, profile, sectionScope);
					var count = registration.Sources.Sum(source => CountPending(source, evaluator));
					if (count > 0) counts.Add(studentId, count);
				}
				catch (EntityNotFoundException exception) when (exception.EntityType == typeof(Student)) { }
				catch (BusinessException exception) when (exception.Code is UserScopeErrorCodes.AccessDenied or
					"Students:Records:OnboardingIncomplete" or AdmissionFormInheritanceErrorCodes.IncompatibleSource)
				{
					// A student whose profile cannot be completed is not part of this queue.
				}
			}
		}
		return counts;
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
