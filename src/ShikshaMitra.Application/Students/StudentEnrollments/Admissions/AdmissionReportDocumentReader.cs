using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Students.StudentEnrollments.Onboarding;
using ShikshaMitra.Students.StudentEnrollments.Settings;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

[RemoteService(false)]
public partial class AdmissionReportDocumentReader(AdmissionApplicationScopeAccessService applicationScope,
	IUserScopeAccessService userScopes, IRepository<AdmissionOffering, Guid> offerings, IRepository<AdmissionCycle, Guid> cycles,
	IRepository<AdmissionApplicant, Guid> applicants, IStudentRepository students, IRepository<StudentOnboardingCase, Guid> cases,
	IRepository<AdmissionApplicationWorkflowInstance, Guid> workflows, IRepository<AdmissionApplicationStageInstance, Guid> stages,
	IRepository<AdmissionWorkflowStageDefinition, Guid> definitions, IRepository<AdmissionDocumentEvidence, Guid> evidence,
	IRepository<AdmissionDocumentReview, Guid> reviews, IRepository<DocumentType, Guid> documentTypes,
	IRepository<StudentDocument, Guid> studentDocuments, AdmissionStudentEvidenceReader studentEvidence,
	AdmissionWorkflowRuntimeValueService runtimeValues,
	IRepository<AdmissionWorkflowTransitionDefinition, Guid> transitions) : ApplicationService, ITransientDependency
{
	private const int SourceBatchSize = 250;
	private const string CaseNameColumn = "Applicant / student";
	private const string ReferenceColumn = "Application / setup reference";
	private const string SectionColumn = "Section";
	private const string DocumentColumn = "Document";
	private const string RequiredColumn = "Requirement";
	private const string StatusColumn = "Verification status";
	private const string ActionColumn = "Last action date";

	private sealed record DocumentRow(Guid CaseId, string Name, string Reference, string Section,
		string Document, string Code, Guid? DocumentTypeId, bool Required, string Status, DateTime? LastAction, bool Satisfied);

	private sealed record PolicyRow(Guid CaseId, AdmissionApplication Application, string Name, Guid StandardId,
		Guid StageId, AdmissionDocumentPolicy Policy);

	public async Task<AdmissionReportPreviewDto> ReadAsync(AdmissionReportInput input)
	{
		var scopedApplications = await applicationScope.GetScopedApplicationsAsync();
		var rows = input.DocumentSection == "setup"
			? await ReadSetupAsync(input, scopedApplications)
			: await ReadAdmissionsAsync(input, scopedApplications);
		var filtered = FilterRows(rows, input).ToList();
		var matchingCases = filtered.Select(row => row.CaseId).ToHashSet();
		var requiredCases = rows.Where(row => row.Required && matchingCases.Contains(row.CaseId))
			.GroupBy(row => row.CaseId).ToList();
		var verifiedCount = requiredCases.Count(group => group.All(row => row.Satisfied));
		var summary = filtered.GroupBy(row => row.Status).ToDictionary(group => group.Key, group => group.Count());
		foreach (var status in new[] { "missing", "pendingReview", "accepted", "replacementRequested", "waived" })
			summary.TryAdd(status, 0);
		summary["verifiedCases"] = verifiedCount;
		summary["pendingCases"] = requiredCases.Count - verifiedCount;
		var page = SortRows(filtered, input.Sorting).Skip(input.SkipCount).Take(input.MaxResultCount).ToList();
		return new()
		{
			Columns = [CaseNameColumn, ReferenceColumn, SectionColumn, DocumentColumn, RequiredColumn, StatusColumn, ActionColumn],
			Rows = page.Select(Map).ToList(),
			TotalCount = filtered.Count,
			Summary = summary,
			SubjectIds = page.Select(row => row.CaseId).Distinct().ToList()
		};
	}

	private async Task<List<DocumentRow>> ReadAdmissionsAsync(AdmissionReportInput input, IQueryable<AdmissionApplication> applications)
	{
		var tenantId = CurrentTenant.Id;
		var allowedOfferings = await GetOfferingsAsync(input);
		var cyclesForYear = (await cycles.GetQueryableAsync()).Where(cycle =>
			cycle.TenantId == tenantId && cycle.AcademicYearId == input.AcademicYearId);
		var applicantsInTenant = (await applicants.GetQueryableAsync()).Where(applicant => applicant.TenantId == tenantId);
		var stageRows = (await stages.GetQueryableAsync()).Where(stage => stage.TenantId == tenantId);
		var documentStages = stageRows.Where(stage => stage.StageType == AdmissionWorkflowStageType.DocumentVerification);
		var activeForms = stageRows.Where(stage => stage.Status == AdmissionRuntimeStageStatus.Active &&
			stage.StageType == AdmissionWorkflowStageType.Form);
		var workflowRows = (await workflows.GetQueryableAsync()).Where(workflow => workflow.TenantId == tenantId);
		var definitionRows = await definitions.GetQueryableAsync();
		var submittedEvidence = (await evidence.GetQueryableAsync()).Where(item => item.TenantId == tenantId);
		var search = input.Search?.Trim().ToLowerInvariant();
		var source =
			from application in applications
			join offering in allowedOfferings on application.AdmissionOfferingId equals offering.Id
			join cycle in cyclesForYear on application.AdmissionCycleId equals cycle.Id
			join applicant in applicantsInTenant on application.ApplicantId equals applicant.Id
			join workflow in workflowRows on application.Id equals workflow.ApplicationId
			join stage in documentStages on workflow.Id equals stage.WorkflowInstanceId
			join definition in definitionRows on stage.DefinitionStageId equals definition.Id
			join form in activeForms on new { StageId = application.CurrentStageInstanceId, stage.WorkflowInstanceId }
				equals new { StageId = (Guid?)form.Id, form.WorkflowInstanceId } into formGroup
			from form in formGroup.DefaultIfEmpty()
			let name = (applicant.FirstName + " " + (applicant.MiddleName ?? "") + " " + (applicant.LastName ?? "")).Replace("  ", " ").Trim()
			let hasHistory = stage.EnteredAt.HasValue || submittedEvidence.Any(item =>
				item.ApplicationId == application.Id && item.StageInstanceId == stage.Id)
			where offering.AdmissionCycleId == cycle.Id && workflow.WorkflowDefinitionId == application.WorkflowDefinitionId &&
				definition.WorkflowDefinitionId == application.WorkflowDefinitionId &&
				definition.StageType == AdmissionWorkflowStageType.DocumentVerification &&
				(hasHistory || (form != null && definition.ConfigurationJson != null &&
					stage.Status == AdmissionRuntimeStageStatus.Pending && workflow.Status == AdmissionWorkflowInstanceStatus.Active &&
					(application.Status == AdmissionApplicationStatus.Draft || application.Status == AdmissionApplicationStatus.Submitted))) &&
				(search == null || name.ToLower().Contains(search) || application.ApplicationNumber.ToLower().Contains(search))
			orderby stage.Id
			select new AdmissionPolicyCandidate
			{
				Application = application, Name = name, StandardId = offering.StandardId, StageId = stage.Id, Definition = definition,
				HasHistory = hasHistory, WorkflowStatus = workflow.Status, StageStatus = stage.Status,
				FormDefinitionId = form == null ? null : form.DefinitionStageId
			};

		var result = new List<DocumentRow>();
		for (var offset = 0; ; offset += SourceBatchSize)
		{
			var batch = await AsyncExecuter.ToListAsync(source.Skip(offset).Take(SourceBatchSize));
			result.AddRange(await EvaluateAsync(await GetAdmissionPoliciesAsync(batch), "Admissions"));
			if (batch.Count < SourceBatchSize) return result;
		}
	}

	private sealed class AdmissionPolicyCandidate
	{
		public AdmissionApplication Application { get; init; } = null!;
		public AdmissionWorkflowStageDefinition Definition { get; init; } = null!;
		public string Name { get; init; } = string.Empty;
		public Guid StandardId { get; init; }
		public Guid StageId { get; init; }
		public Guid? FormDefinitionId { get; init; }
		public bool HasHistory { get; init; }
		public AdmissionWorkflowInstanceStatus WorkflowStatus { get; init; }
		public AdmissionRuntimeStageStatus StageStatus { get; init; }
	}

	private async Task<List<DocumentRow>> ReadSetupAsync(AdmissionReportInput input, IQueryable<AdmissionApplication> applications)
	{
		var tenantId = CurrentTenant.Id;
		var allowedOfferings = await GetOfferingsAsync(input, useIntendedPlacement: true);
		var assignedCases = StudentOnboardingAppService.ApplyCaseScope(
			(await cases.GetQueryableAsync()).Where(item => item.TenantId == tenantId && item.AcademicYearId == input.AcademicYearId &&
				item.Status != StudentOnboardingStatus.Cancelled), await userScopes.GetCurrentUserScopeAsync());
		if (input.BoardId is Guid boardId) assignedCases = assignedCases.Where(item => item.IntendedBoardId == boardId);
		if (input.MediumId is Guid mediumId) assignedCases = assignedCases.Where(item => item.IntendedMediumId == mediumId);
		if (input.StandardId is Guid standardId) assignedCases = assignedCases.Where(item => item.IntendedStandardId == standardId);
		var allStudents = (await students.GetQueryableWithoutAutoIncludesAsync()).Where(student => student.TenantId == tenantId);
		var search = input.Search?.Trim().ToLowerInvariant();
		var source =
			from item in assignedCases
			join application in applications on item.ApplicationId equals application.Id
			join offering in allowedOfferings on item.OfferingId equals offering.Id
			join student in allStudents on item.StudentId equals student.Id
			let name = ((student.FirstName ?? "") + " " + (student.MiddleName ?? "") + " " + (student.LastName ?? "")).Replace("  ", " ").Trim()
			where application.Status == AdmissionApplicationStatus.AdmissionFinalized && application.OnboardingCaseId == item.Id &&
				application.StudentId == item.StudentId && application.AdmissionOfferingId == item.OfferingId &&
				(search == null || name.ToLower().Contains(search) || application.ApplicationNumber.ToLower().Contains(search))
			orderby item.Id
			select new SetupRow { Case = item, Application = application, Name = name };

		var result = new List<DocumentRow>();
		List<DocumentType>? legacyTypes = null;
		for (var offset = 0; ; offset += SourceBatchSize)
		{
			var batch = await AsyncExecuter.ToListAsync(source.Skip(offset).Take(SourceBatchSize));
			var policies = batch.SelectMany(row => OnboardingRequirementSnapshotService.Read(row.Case).Select(snapshot =>
				new PolicyRow(row.Case.Id, row.Application, row.Name, row.Case.IntendedStandardId, snapshot.StageId, snapshot.Policy))).ToList();
			result.AddRange(await EvaluateAsync(await GetPinnedSetupPoliciesAsync(policies), "Student Setup"));
			var legacy = batch.Where(row => !row.Case.ExtraProperties.ContainsKey("DocumentPoliciesSnapshot")).ToList();
			if (legacy.Count > 0)
			{
				legacyTypes ??= await documentTypes.GetListAsync(item => item.TenantId == tenantId);
				result.AddRange(await ReadLegacySetupAsync(legacy, legacyTypes, applications));
			}
			if (batch.Count < SourceBatchSize) return result;
		}
	}

	private async Task<IQueryable<AdmissionOffering>> GetOfferingsAsync(AdmissionReportInput input, bool useIntendedPlacement = false)
	{
		var tenantId = CurrentTenant.Id;
		return (await offerings.GetQueryableAsync()).Where(offering => offering.TenantId == tenantId &&
			(!input.CycleId.HasValue || offering.AdmissionCycleId == input.CycleId.Value) &&
			(!input.OfferingId.HasValue || offering.Id == input.OfferingId.Value) &&
			(!input.Track.HasValue || offering.Track == (AdmissionTrack)input.Track.Value) &&
			(useIntendedPlacement || ((!input.BoardId.HasValue || offering.BoardId == input.BoardId.Value) &&
				(!input.MediumId.HasValue || offering.MediumId == input.MediumId.Value) &&
				(!input.StandardId.HasValue || offering.StandardId == input.StandardId.Value))));
	}

	private sealed class SetupRow
	{
		public StudentOnboardingCase Case { get; init; } = null!;
		public AdmissionApplication Application { get; init; } = null!;
		public string Name { get; init; } = string.Empty;
	}

	private static IEnumerable<DocumentRow> FilterRows(IEnumerable<DocumentRow> rows, AdmissionReportInput input)
	{
		var type = input.DocumentType?.Trim();
		var isTypeId = Guid.TryParse(type, out var typeId);
		var (start, end) = AdmissionReportCriteria.LocalWindow(input);
		return rows.Where(row => (!input.Required.HasValue || row.Required == input.Required.Value) &&
			(input.DocumentStatus == null || string.Equals(input.DocumentStatus, row.Status, StringComparison.Ordinal)) &&
			(type == null || (isTypeId ? row.DocumentTypeId == typeId : row.Document.Contains(type, StringComparison.OrdinalIgnoreCase) ||
				string.Equals(row.Code, type, StringComparison.OrdinalIgnoreCase))) &&
			(!start.HasValue || row.LastAction >= start) && (!end.HasValue || row.LastAction < end));
	}

	private static IEnumerable<DocumentRow> SortRows(List<DocumentRow> rows, string? sorting)
	{
		var sort = sorting?.Trim().ToLowerInvariant() ?? "";
		var separator = sort.LastIndexOf(' ');
		var column = separator < 0 ? "" : sort[..separator];
		var comparer = StringComparer.OrdinalIgnoreCase;
		Func<DocumentRow, string?>? selectText = column switch
		{
			"applicant / student" => row => row.Name,
			"application / setup reference" => row => row.Reference,
			"section" => row => row.Section,
			"document" => row => row.Document,
			"requirement" => row => row.Required ? "Required" : "Optional",
			"verification status" => row => DisplayStatus(row.Status),
			_ => null
		};
		var ascending = sort.EndsWith(" asc", StringComparison.Ordinal);
		var ordered = selectText != null
			? ascending ? rows.OrderBy(selectText, comparer) : rows.OrderByDescending(selectText, comparer)
			: ascending ? rows.OrderBy(row => row.LastAction) : rows.OrderByDescending(row => row.LastAction);
		return ordered.ThenBy(row => row.Reference, comparer).ThenBy(row => row.Document, comparer)
			.ThenBy(row => row.CaseId);
	}

	private static Dictionary<string, string?> Map(DocumentRow row) => new()
	{
		[CaseNameColumn] = row.Name,
		[ReferenceColumn] = row.Reference,
		[SectionColumn] = row.Section,
		[DocumentColumn] = row.Document,
		[RequiredColumn] = row.Required ? "Required" : "Optional",
		[StatusColumn] = DisplayStatus(row.Status),
		[ActionColumn] = row.LastAction is DateTime date
			? AdmissionReportCriteria.LocalDate(date).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : null
	};

	private static string DisplayStatus(string status) => status switch
	{
		"pendingReview" => "Pending review",
		"accepted" => "Accepted",
		"replacementRequested" => "Replacement requested",
		"waived" => "Waived",
		_ => "Missing"
	};
}
