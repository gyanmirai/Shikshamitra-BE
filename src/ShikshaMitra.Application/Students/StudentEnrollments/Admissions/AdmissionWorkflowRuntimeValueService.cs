using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

[RemoteService(false)]
public class AdmissionWorkflowRuntimeValueService(
	IRepository<AdmissionFormInstance, Guid> forms,
	IRepository<AdmissionFormFieldValue, Guid> values,
	IRepository<AdmissionInquiry, Guid> inquiries,
	AdmissionAssessmentRuntimeService assessments) : ITransientDependency
{
	public async Task<IReadOnlyDictionary<string, string>> ReadAsync(AdmissionApplication application, Guid? assessmentStageId = null, bool protectManagedFacts = false)
	{
		var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
		{
			["application.status"] = application.Status.ToString()
		};
		var form = await forms.FindAsync(item => item.ApplicationId == application.Id);
		if (form != null)
			AddFormFacts(result, await values.GetListAsync(item => item.FormInstanceId == form.Id));
		if (assessmentStageId.HasValue || protectManagedFacts) result["application.status"] = application.Status.ToString();
		if (protectManagedFacts)
		{
			RemoveManagedFacts(result);
			if (application.InquiryId is Guid inquiryId)
				AddInquiryFacts(application, await inquiries.FindAsync(inquiryId), result);
		}
		await assessments.AddFactsAsync(application.Id, result, assessmentStageId);
		return result;
	}

	internal async Task<Dictionary<Guid, Dictionary<string, string>>> ReadDocumentBatchAsync(
		IReadOnlyCollection<AdmissionApplication> applications)
	{
		if (applications.Count == 0) return [];
		var applicationIds = applications.Select(application => application.Id).ToArray();
		var inquiryIds = applications.Where(application => application.InquiryId.HasValue)
			.Select(application => application.InquiryId!.Value).Distinct().ToArray();
		var formRows = await forms.GetListAsync(form => Enumerable.Contains(applicationIds, form.ApplicationId));
		var formByApplication = formRows.ToDictionary(form => form.ApplicationId, form => form.Id);
		var formIds = formRows.Select(form => form.Id).ToArray();
		var valuesByForm = (formIds.Length == 0 ? [] :
			await values.GetListAsync(value => Enumerable.Contains(formIds, value.FormInstanceId))).ToLookup(value => value.FormInstanceId);
		var inquiryById = (inquiryIds.Length == 0 ? [] :
			await inquiries.GetListAsync(inquiry => Enumerable.Contains(inquiryIds, inquiry.Id))).ToDictionary(inquiry => inquiry.Id);
		var latestAttempts = await assessments.GetLatestByApplicationAsync(applicationIds);
		return applications.ToDictionary(application => application.Id, application =>
		{
			var facts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			if (formByApplication.TryGetValue(application.Id, out var formId)) AddFormFacts(facts, valuesByForm[formId]);
			facts["application.status"] = application.Status.ToString();
			RemoveManagedFacts(facts);
			if (application.InquiryId is Guid inquiryId) AddInquiryFacts(application, inquiryById.GetValueOrDefault(inquiryId), facts);
			foreach (var pair in AdmissionAssessmentEvidence.GetFacts(latestAttempts.GetValueOrDefault(application.Id)))
				facts[pair.Key] = pair.Value;
			return facts;
		});
	}

	/// <summary>Reads the same form and managed assessment facts for scoped workbench contexts in two bounded queries.</summary>
	public async Task<Dictionary<Guid, Dictionary<string, string>>> ReadAssessmentBatchAsync(
		IReadOnlyCollection<AdmissionAssessmentContext> contexts, IReadOnlyCollection<AdmissionAssessmentAttempt> attemptRows)
		=> await ReadAssessmentBatchAsync(contexts.Select(context =>
			new AssessmentFactsContext(context.Application.Id, context.Stage.Id, context.Application.Status)).ToList(), attemptRows);

	internal sealed record AssessmentFactsContext(Guid ApplicationId, Guid StageId, AdmissionApplicationStatus Status);

	internal async Task<Dictionary<Guid, Dictionary<string, string>>> ReadAssessmentBatchAsync(
		IReadOnlyCollection<AssessmentFactsContext> contexts, IReadOnlyCollection<AdmissionAssessmentAttempt> attemptRows)
	{
		if (contexts.Count == 0) return [];
		var ids = contexts.Select(context => context.ApplicationId).Distinct().ToArray();
		var formRows = await forms.GetListAsync(form => Enumerable.Contains(ids, form.ApplicationId));
		var formIds = formRows.Select(form => form.Id).ToArray();
		var fieldRows = await values.GetListAsync(value => Enumerable.Contains(formIds, value.FormInstanceId));
		var applicationByForm = formRows.ToDictionary(form => form.Id, form => form.ApplicationId);
		var result = contexts.ToDictionary(context => context.StageId,
			context => new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));
		var fieldsByApplication = fieldRows.ToLookup(field => applicationByForm[field.FormInstanceId]);
		var attemptsByStage = attemptRows.ToLookup(attempt => attempt.StageInstanceId);
		foreach (var context in contexts)
		{
			var facts = result[context.StageId];
			foreach (var field in fieldsByApplication[context.ApplicationId])
			{
				var value = AdmissionApplicationValueConverter.Unwrap(field.ValueJson);
				facts[field.FieldCode] = value;
				facts[$"application.{field.FieldCode}"] = value;
			}
			facts["application.status"] = context.Status.ToString();
			foreach (var key in facts.Keys.Where(key => key.StartsWith("assessment.", StringComparison.OrdinalIgnoreCase)).ToArray()) facts.Remove(key);
			var attempt = attemptsByStage[context.StageId].Where(attempt => attempt.Status != "cancelled")
				.OrderByDescending(attempt => attempt.CreationTime).ThenByDescending(attempt => attempt.AttemptNumber).FirstOrDefault();
			foreach (var pair in AdmissionAssessmentEvidence.GetFacts(attempt)) facts[pair.Key] = pair.Value;
		}
		return result;
	}
	private static void AddFormFacts(Dictionary<string, string> facts, IEnumerable<AdmissionFormFieldValue> fields)
	{
		foreach (var field in fields)
		{
			var value = AdmissionApplicationValueConverter.Unwrap(field.ValueJson);
			facts[field.FieldCode] = value;
			facts[$"application.{field.FieldCode}"] = value;
		}
	}

	private static void RemoveManagedFacts(Dictionary<string, string> facts)
	{
		foreach (var key in facts.Keys.Where(key => key.StartsWith("assessment.", StringComparison.OrdinalIgnoreCase) ||
			key.StartsWith("documents.", StringComparison.OrdinalIgnoreCase) || key.StartsWith("inquiry.", StringComparison.OrdinalIgnoreCase)).ToArray())
			facts.Remove(key);
	}

	private static void AddInquiryFacts(AdmissionApplication application, AdmissionInquiry? inquiry, Dictionary<string, string> result)
	{
		if (inquiry == null || inquiry.ApplicantId != application.ApplicantId) return;
		if (!string.IsNullOrWhiteSpace(inquiry.FormResponseSnapshotJson))
		{
			using var document = JsonDocument.Parse(inquiry.FormResponseSnapshotJson);
			if (document.RootElement.ValueKind == JsonValueKind.Object)
				foreach (var item in document.RootElement.EnumerateObject())
					result[$"inquiry.{item.Name}"] = AdmissionApplicationValueConverter.Unwrap(item.Value.ValueKind == JsonValueKind.String ? item.Value.GetString() : item.Value.GetRawText());
		}
		result["inquiry.status"] = inquiry.Status.ToString();
		result["inquiry.source"] = inquiry.Source.ToString();
	}
}
