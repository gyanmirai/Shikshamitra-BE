using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using ShikshaMitra.Students.StudentEnrollments;
using ShikshaMitra.Students.StudentEnrollments.Onboarding;
using ShikshaMitra.Students.Portal;
using Volo.Abp.Application.Services;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Students.Records;

/// <summary>Reads submitted Registration evidence, never mutable drafts or Inquiry answers.</summary>
[Volo.Abp.RemoteService(false)]
public class StudentRecordRegistrationReader(
	IRepository<AdmissionApplication, Guid> applications, IRepository<StudentOnboardingCase, Guid> cases,
	IRepository<AdmissionFormInstance, Guid> instances, IRepository<AdmissionFormSubmission, Guid> submissions,
	IRepository<AdmissionFormDefinition, Guid> forms,
	IRepository<AdmissionOffering, Guid> offerings,
	IRepository<StudentEnrollment, Guid> allEnrollments,
	IRepository<StudentOnboardingEvent, Guid> events,
	StudentRecordsEnrollmentScopeService enrollmentScope) : ApplicationService, ITransientDependency
{
	private Task<IQueryable<RegistrationRow>> GetSourceRowsAsync(Guid studentId, bool scoped) =>
		GetSourceRowsAsync([studentId], scoped);

	private async Task<IQueryable<RegistrationRow>> GetSourceRowsAsync(Guid[] studentIds, bool scoped)
	{
		var enrollmentQuery = scoped ? await enrollmentScope.GetQueryableAsync() : await allEnrollments.GetQueryableAsync();
		return await GetSourceRowsAsync(enrollmentQuery.Where(enrollment => Enumerable.Contains(studentIds, enrollment.StudentId)));
	}

	private async Task<IQueryable<RegistrationRow>> GetSourceRowsAsync(IQueryable<StudentEnrollment> enrollmentQuery)
	{
		var caseQuery = await cases.GetQueryableAsync();
		var applicationQuery = await applications.GetQueryableAsync();
		var instanceQuery = await instances.GetQueryableAsync();
		var formQuery = await forms.GetQueryableAsync();
		var submissionQuery = await submissions.GetQueryableAsync();
		var eventQuery = await events.GetQueryableAsync();
		var offeringQuery = await offerings.GetQueryableAsync();
		return from enrollment in enrollmentQuery
			join onboarding in caseQuery on (Guid?)enrollment.Id equals onboarding.StudentEnrollmentId
			join application in applicationQuery on onboarding.ApplicationId equals application.Id
			join instance in instanceQuery on application.Id equals instance.ApplicationId
			join form in formQuery on instance.FormDefinitionId equals form.Id
			where enrollment.TenantId == CurrentTenant.Id &&
				onboarding.TenantId == CurrentTenant.Id && onboarding.StudentId == enrollment.StudentId &&
				onboarding.AcademicYearId == enrollment.AcademicYearId && onboarding.Status != StudentOnboardingStatus.Cancelled &&
				application.TenantId == CurrentTenant.Id && (application.StudentId == enrollment.StudentId || application.EnrolledStudentId == enrollment.StudentId) &&
				(application.Status == AdmissionApplicationStatus.AdmissionFinalized || application.Status == AdmissionApplicationStatus.Enrolled) &&
				instance.TenantId == CurrentTenant.Id && form.TenantId == CurrentTenant.Id &&
				form.Purpose == AdmissionFormPurpose.Registration && form.Version == instance.FormVersion &&
				submissionQuery.Any(s => s.TenantId == CurrentTenant.Id && s.ApplicationId == application.Id && s.FormInstanceId == instance.Id &&
					(!application.FinalizedAt.HasValue || s.SubmittedAt <= application.FinalizedAt.Value))
			orderby onboarding.CreationTime, onboarding.Id
			select new RegistrationRow
			{
				StudentId = enrollment.StudentId, ApplicationId = application.Id, ApplicationNumber = application.ApplicationNumber,
				AcademicYearId = enrollment.AcademicYearId, FormInstanceId = instance.Id,
				FormDefinitionId = form.Id, FormVersion = form.Version, FinalizedAt = application.FinalizedAt, OnboardingCaseId = onboarding.Id,
				OfferingFormId = offeringQuery.Where(o => o.Id == application.AdmissionOfferingId && o.TenantId == CurrentTenant.Id)
					.Select(o => o.AdmittedStudentFormDefinitionId ?? o.ApplicationFormDefinitionId).FirstOrDefault(),
				InquiryId = application.InquiryId,
				ApplicantId = application.ApplicantId, OfferingId = application.AdmissionOfferingId, CycleId = application.AdmissionCycleId,
				ActivatedAt = eventQuery.Where(e => e.TenantId == CurrentTenant.Id && e.OnboardingCaseId == onboarding.Id && e.EventType == "Activated")
					.OrderBy(e => e.CreationTime).Select(e => (DateTime?)e.CreationTime).FirstOrDefault() ??
					(enrollment.OnboardingCaseId == onboarding.Id ? (DateTime?)enrollment.CreationTime : onboarding.CompletedAt),
				OnboardingStatus = onboarding.Status, CompletedAt = onboarding.CompletedAt
			};
	}

	internal async Task<(HashSet<Guid> StudentIds, Dictionary<Guid, Guid?> Lineage)> GetOfferingLayoutCandidatesAsync(Guid[] studentIds) =>
		await GetOfferingLayoutCandidatesAsync(await GetSourceRowsAsync(studentIds, true));

	internal async Task<(HashSet<Guid> StudentIds, Dictionary<Guid, Guid?> Lineage)> GetOfferingLayoutCandidatesAsync(IQueryable<Guid> studentIds)
	{
		var scopedEnrollments = await enrollmentScope.GetQueryableAsync();
		return await GetOfferingLayoutCandidatesAsync(await GetSourceRowsAsync(scopedEnrollments.Where(enrollment => studentIds.Contains(enrollment.StudentId))));
	}

	private async Task<(HashSet<Guid> StudentIds, Dictionary<Guid, Guid?> Lineage)> GetOfferingLayoutCandidatesAsync(IQueryable<RegistrationRow> rows)
	{
		var layouts = (await forms.GetQueryableAsync()).Where(form => form.TenantId == CurrentTenant.Id &&
			form.Purpose == AdmissionFormPurpose.Registration && form.Status != AdmissionFormStatus.Draft);
		var candidates = await AsyncExecuter.ToListAsync((from row in rows
			join layout in layouts on row.OfferingFormId equals (Guid?)layout.Id
			where layout.Version > row.FormVersion
			select new { row.StudentId, row.FormDefinitionId, LayoutId = layout.Id }).Distinct());
		if (candidates.Count == 0) return ([], []);
		var parents = await ReadLineageAsync();
		return (candidates.Where(row => Family(row.FormDefinitionId, parents) == Family(row.LayoutId, parents))
			.Select(row => row.StudentId).ToHashSet(), parents);
	}
	internal Task<List<Guid>> GetSourceYearIdsAsync(Guid studentId)
	{
		var read = StudentProfileReadContext.Get(CurrentUnitOfWork, CurrentTenant.Id, CurrentUser.Id, studentId);
		return read == null ? LoadAsync() : read.ReadAsync(nameof(GetSourceYearIdsAsync), LoadAsync);

		async Task<List<Guid>> LoadAsync() =>
			await AsyncExecuter.ToListAsync((await GetSourceRowsAsync(studentId, false)).Select(x => x.AcademicYearId).Distinct());
	}
	internal async Task<Guid?> GetBaselineSubmissionIdAsync(Guid studentId)
	{
		var row = await AsyncExecuter.FirstOrDefaultAsync(await GetSourceRowsAsync(studentId, false));
		if (row == null) return null;
		return await AsyncExecuter.FirstOrDefaultAsync((await submissions.GetQueryableAsync()).Where(x => x.TenantId == CurrentTenant.Id &&
			x.ApplicationId == row.ApplicationId && x.FormInstanceId == row.FormInstanceId && (!row.FinalizedAt.HasValue || x.SubmittedAt <= row.FinalizedAt))
			.OrderByDescending(x => x.AttemptNumber).ThenByDescending(x => x.SubmittedAt).Select(x => (Guid?)x.Id));
	}
	internal Task<(bool BaselineReadable, HashSet<Guid> SubmissionIds)> GetSourceVisibilityAsync(Guid studentId)
	{
		var read = StudentProfileReadContext.Get(CurrentUnitOfWork, CurrentTenant.Id, CurrentUser.Id, studentId);
		return read == null ? LoadSourceVisibilityAsync(studentId)
			: read.ReadAsync(nameof(GetSourceVisibilityAsync), () => LoadSourceVisibilityAsync(studentId));
	}

	private async Task<(bool BaselineReadable, HashSet<Guid> SubmissionIds)> LoadSourceVisibilityAsync(Guid studentId)
	{
		var rows = await AsyncExecuter.ToListAsync((await GetSourceRowsAsync(studentId, true)).Select(x => new { x.ApplicationId, x.FormInstanceId, x.FinalizedAt }));
		var baseline = await AsyncExecuter.FirstOrDefaultAsync((await GetSourceRowsAsync(studentId, false)).Select(x => (Guid?)x.ApplicationId));
		var ids = rows.Select(x => x.FormInstanceId).Distinct().ToArray();
		var submitted = await AsyncExecuter.ToListAsync((await submissions.GetQueryableAsync()).Where(x => x.TenantId == CurrentTenant.Id && Enumerable.Contains(ids, x.FormInstanceId))
			.Select(x => new { x.Id, x.FormInstanceId, x.ApplicationId, x.AttemptNumber, x.SubmittedAt }));
		return (!baseline.HasValue || rows.Any(x => x.ApplicationId == baseline), rows.Select(row => submitted.Where(x => x.FormInstanceId == row.FormInstanceId &&
			x.ApplicationId == row.ApplicationId && (!row.FinalizedAt.HasValue || x.SubmittedAt <= row.FinalizedAt)).OrderByDescending(x => x.AttemptNumber)
			.ThenByDescending(x => x.SubmittedAt).Select(x => x.Id).FirstOrDefault()).Where(id => id != Guid.Empty).ToHashSet());
	}
	public Task<List<StudentRecordRegistrationSourceDto>> GetAsync(Guid studentId) => ReadAsync(studentId, true, null);
	internal Task<List<StudentRecordRegistrationSourceDto>> GetAsync(Guid studentId, StudentRecordRegistrationReadScope? scope, bool includeOfferingLayout = false,
		IReadOnlyDictionary<Guid, Guid?>? layoutLineage = null) => ReadAsync(studentId, true, scope, includeOfferingLayout, layoutLineage);
	internal async Task<List<StudentRecordRegistrationSourceDto>> GetForPortalAsync(Guid studentId)
	{
		await LazyServiceProvider.LazyGetRequiredService<ShikshaMitra.Students.Portal.StudentPortalAccessService>().ResolveStudentAsync(studentId);
		return await ReadAsync(studentId, false, null);
	}
	private async Task<List<StudentRecordRegistrationSourceDto>> ReadAsync(Guid studentId, bool scoped, StudentRecordRegistrationReadScope? readScope,
		bool includeOfferingLayout = false, IReadOnlyDictionary<Guid, Guid?>? layoutLineage = null)
	{
		readScope?.RequireContext(studentId, CurrentTenant.Id, CurrentUser.Id, CurrentUnitOfWork);
		// Scope and provenance remain fresh; only immutable material behind the exact
		// authorized source IDs can be shared inside the save transaction.
		var rows = await AsyncExecuter.ToListAsync(await GetSourceRowsAsync(studentId, scoped));
		if (rows.Count == 0) return [];
		// A narrower user's visible returning admission must never become a new baseline.
		var baseline = await AsyncExecuter.FirstOrDefaultAsync((await GetSourceRowsAsync(studentId, false)).Select(x => (Guid?)x.ApplicationId));
		var material = await LoadMaterialAsync(rows, readScope, includeOfferingLayout, layoutLineage);
		return MapSources(rows, baseline, material, includeOfferingLayout);
	}

	internal sealed record PendingRegistration(List<StudentRecordRegistrationSourceDto> Sources, bool BaselineReadable, Guid[] SourceYears);

	internal async Task<Dictionary<Guid, PendingRegistration>> ReadPendingAsync(Guid[] studentIds,
		IReadOnlyDictionary<Guid, Guid?> lineage)
	{
		var rows = await AsyncExecuter.ToListAsync(await GetSourceRowsAsync(studentIds, true));
		if (rows.Count == 0) return [];
		// Only provenance crosses the enrollment visibility boundary. A later visible admission cannot become the baseline.
		var history = (await AsyncExecuter.ToListAsync((await GetSourceRowsAsync(studentIds, false))
			.Select(row => new { row.StudentId, row.ApplicationId, row.AcademicYearId }))).ToLookup(row => row.StudentId);
		var material = await LoadMaterialAsync(rows, null, true, lineage);
		var result = new Dictionary<Guid, PendingRegistration>();
		foreach (var group in rows.GroupBy(row => row.StudentId))
		{
			var admissions = history[group.Key];
			var baseline = admissions.Select(row => (Guid?)row.ApplicationId).FirstOrDefault();
			try
			{
				var sources = MapSources(group, baseline, material, true);
				if (sources.Any(source => source.OfferingLayout != null))
					result.Add(group.Key, new(sources, baseline.HasValue && group.Any(row => row.ApplicationId == baseline),
						admissions.Select(row => row.AcademicYearId).Distinct().ToArray()));
			}
			catch (Volo.Abp.BusinessException exception) when (exception.Code == AdmissionFormInheritanceErrorCodes.IncompatibleSource)
			{
				// A captured source incompatible with the new form cannot be completed from the directory.
			}
		}
		return result;
	}

	private sealed record RegistrationMaterial(Dictionary<Guid, AdmissionFormInstance> Instances,
		ILookup<Guid, AdmissionFormSubmission> Submissions, IReadOnlyDictionary<Guid, Guid?> Parents,
		Dictionary<Guid, AdmissionFormDefinition> Definitions, ILookup<Guid, AdmissionFormSectionDefinition> Sections,
		ILookup<Guid, AdmissionFormFieldDefinition> Fields, Dictionary<Guid, AdmissionInquiry> Inquiries);

	private async Task<RegistrationMaterial> LoadMaterialAsync(List<RegistrationRow> rows, StudentRecordRegistrationReadScope? readScope,
		bool includeOfferingLayout, IReadOnlyDictionary<Guid, Guid?>? layoutLineage)
	{
		var instanceIds = rows.Select(x => x.FormInstanceId).Distinct().ToArray();
		var sourceInstances = (await ReadImmutableAsync(readScope, StudentRecordRegistrationReadScope.Key("instances", instanceIds),
			() => instances.GetListAsync(x => x.TenantId == CurrentTenant.Id && Enumerable.Contains(instanceIds, x.Id))))
			.ToDictionary(instance => instance.Id);
		var submissionRows = await ReadImmutableAsync(readScope, StudentRecordRegistrationReadScope.Key("submissions", instanceIds),
			() => submissions.GetListAsync(x => x.TenantId == CurrentTenant.Id && Enumerable.Contains(instanceIds, x.FormInstanceId)));
		// Tenant-bounded scalar ancestry resolves real version families; labels and reused codes are not identity.
		var parents = layoutLineage ?? await ReadImmutableAsync(readScope, "lineage", ReadLineageAsync);
		var definitionIds = rows.SelectMany(x => includeOfferingLayout && x.OfferingFormId.HasValue && Family(x.FormDefinitionId, parents) == Family(x.OfferingFormId.Value, parents)
			? new[] { x.FormDefinitionId, x.OfferingFormId.Value } : new[] { x.FormDefinitionId }).Distinct().ToArray();
		var definitions = (await ReadImmutableAsync(readScope, StudentRecordRegistrationReadScope.Key("definitions", definitionIds),
			() => forms.GetListAsync(x => x.TenantId == CurrentTenant.Id && Enumerable.Contains(definitionIds, x.Id)))).ToDictionary(x => x.Id);
		// A qualifying offering may inherit an Inquiry. Load only the linked, tenant-owned sources,
		// then validate the applicant, cycle, offering and captured version for each admission below.
		var inquiryIds = rows.Where(row => includeOfferingLayout && row.InquiryId.HasValue &&
			row.OfferingFormId is Guid id && id != row.FormDefinitionId && definitions.TryGetValue(id, out var form) &&
			form.Version > row.FormVersion && form.Status != AdmissionFormStatus.Draft &&
			AdmissionFormInheritanceMetadataStore.ReadPolicy(form)?.Enabled == true)
			.Select(row => row.InquiryId!.Value).Distinct().ToArray();
		var inquiries = new Dictionary<Guid, AdmissionInquiry>();
		if (inquiryIds.Length > 0)
		{
			var query = await LazyServiceProvider.LazyGetRequiredService<IRepository<AdmissionInquiry, Guid>>().GetQueryableAsync();
			var linked = (from row in rows where row.InquiryId.HasValue
				select (row.InquiryId!.Value, row.ApplicantId, row.OfferingId, row.CycleId)).ToHashSet();
			inquiries = (await AsyncExecuter.ToListAsync(query.Where(item => item.TenantId == CurrentTenant.Id &&
				Enumerable.Contains(inquiryIds, item.Id)))).Where(item => item.ApplicantId is Guid applicant &&
					item.AdmissionOfferingId is Guid offering && linked.Contains((item.Id, applicant, offering, item.AdmissionCycleId)))
				.ToDictionary(item => item.Id);
			var sourceIds = inquiries.Values.Where(item => item.FormResponseDefinitionId.HasValue)
				.Select(item => item.FormResponseDefinitionId!.Value).Except(definitionIds).ToArray();
			if (sourceIds.Length > 0)
			{
				foreach (var source in await forms.GetListAsync(form => form.TenantId == CurrentTenant.Id &&
					Enumerable.Contains(sourceIds, form.Id))) definitions.Add(source.Id, source);
				definitionIds = definitions.Keys.ToArray();
			}
		}
		var sectionRows = await ReadImmutableAsync(readScope, StudentRecordRegistrationReadScope.Key("sections", definitionIds),
			() => LazyServiceProvider.LazyGetRequiredService<IRepository<AdmissionFormSectionDefinition, Guid>>()
				.GetListAsync(x => Enumerable.Contains(definitionIds, x.FormDefinitionId)));
		var fieldRows = await ReadImmutableAsync(readScope, StudentRecordRegistrationReadScope.Key("fields", definitionIds),
			() => LazyServiceProvider.LazyGetRequiredService<IRepository<AdmissionFormFieldDefinition, Guid>>()
				.GetListAsync(x => Enumerable.Contains(definitionIds, x.FormDefinitionId)));
		return new(sourceInstances, submissionRows.ToLookup(row => row.FormInstanceId), parents, definitions,
			sectionRows.ToLookup(row => row.FormDefinitionId), fieldRows.ToLookup(row => row.FormDefinitionId), inquiries);
	}

	private static List<StudentRecordRegistrationSourceDto> MapSources(IEnumerable<RegistrationRow> rows,
		Guid? baseline, RegistrationMaterial material, bool includeOfferingLayout)
	{
		var (sourceInstances, submissionRows, parents, definitions, sectionRows, fieldRows, inquiries) = material;
		var result = new List<StudentRecordRegistrationSourceDto>();
		foreach (var row in rows.DistinctBy(x => x.ApplicationId))
		{
			var submission = submissionRows[row.FormInstanceId].Where(x => x.ApplicationId == row.ApplicationId &&
				(!row.FinalizedAt.HasValue || x.SubmittedAt <= row.FinalizedAt.Value)).OrderByDescending(x => x.AttemptNumber).ThenByDescending(x => x.SubmittedAt).FirstOrDefault();
			if (submission == null) continue;
			var definition = definitions[row.FormDefinitionId];
			var frozen = AdmissionEffectiveFormStore.Read(sourceInstances[row.FormInstanceId]);
			if (frozen == null) AdmissionEffectiveFormStore.EnsureLegacyAllowed(definition);
			var dto = frozen?.Definition ?? AdmissionApplicationFormService.MapDefinition(definition,
				sectionRows[definition.Id], fieldRows[definition.Id].ToList());
			var family = Family(definition.Id, parents);
			AdmissionFormDto? layout = null;
			if (includeOfferingLayout && row.OfferingFormId is Guid currentId && currentId != definition.Id &&
				definitions.TryGetValue(currentId, out var current) && current.Purpose == AdmissionFormPurpose.Registration &&
				current.Status != AdmissionFormStatus.Draft && current.Version > definition.Version && Family(current.Id, parents) == family)
			{
				var currentSections = sectionRows[currentId].OrderBy(x => x.DisplayOrder).ToList();
				var currentFields = fieldRows[currentId].OrderBy(x => x.DisplayOrder).ToList();
				layout = AdmissionFormAppService.Map(current, currentSections, currentFields);
				if (layout.Inheritance?.Enabled == true && row.InquiryId.HasValue)
				{
					if (!inquiries.TryGetValue(row.InquiryId.Value, out var inquiry) || inquiry.ApplicantId != row.ApplicantId ||
						inquiry.AdmissionOfferingId != row.OfferingId || inquiry.AdmissionCycleId != row.CycleId ||
						inquiry.FormResponseDefinitionId is not Guid sourceId ||
						frozen?.InquiryFormDefinitionId is Guid capturedId && capturedId != sourceId ||
						!definitions.TryGetValue(sourceId, out var source))
						throw new Volo.Abp.BusinessException(AdmissionFormInheritanceErrorCodes.IncompatibleSource);
					var sourceForm = AdmissionFormAppService.Map(source, sectionRows[sourceId].OrderBy(x => x.DisplayOrder).ToList(),
						fieldRows[sourceId].OrderBy(x => x.DisplayOrder).ToList());
					var preview = AdmissionFormInheritanceService.ComposePublished(layout, sourceForm, true,
						AdmissionPublicInquirySchema.ReadCaptured(inquiry));
					if (!preview.IsValid) throw new Volo.Abp.BusinessException(AdmissionFormInheritanceErrorCodes.IncompatibleSource);
					AdmissionEffectiveFormResolver.PrepareSourceContext(preview, AdmissionEffectiveFormResolver.ReadInquiryValues(inquiry.FormResponseSnapshotJson));
					layout = preview.Definition;
				}
			}
			if (includeOfferingLayout && frozen != null)
			{
				// Legacy runtime DTOs omitted authoring identities. Match only persisted questions.
				var originals = fieldRows[definition.Id].ToDictionary(x => x.Id);
				foreach (var field in dto.Sections.SelectMany(s => s.Fields))
					if (field.FieldIdentity == null && originals.TryGetValue(field.Id, out var original))
						field.FieldIdentity = AdmissionFormInheritanceMetadataStore.Identity(definition, original);
			}
			result.Add(new()
			{
				ApplicationId = row.ApplicationId, ApplicationNumber = row.ApplicationNumber, AcademicYearId = row.AcademicYearId,
				FormInstanceId = row.FormInstanceId, SubmissionId = submission.Id, SubmittedAt = submission.SubmittedAt,
				FinalizedAt = row.FinalizedAt, OnboardingCaseId = row.OnboardingCaseId, ActivatedAt = row.ActivatedAt,
				OnboardingStatus = row.OnboardingStatus.ToString(), FormDefinitionId = definition.Id, FormFamilyId = family,
				FormVersion = definition.Version, FormName = definition.Name, Definition = dto, OfferingLayout = layout,
				OriginalValues = ReadValues(dto, submission.SnapshotJson), IsBaseline = row.ApplicationId == baseline
			});
		}
		return result;
	}

	private async Task<Dictionary<Guid, Guid?>> ReadLineageAsync() => (await AsyncExecuter.ToListAsync(
		(await forms.GetQueryableAsync()).Where(x => x.TenantId == CurrentTenant.Id).Select(x => new { x.Id, x.ParentVersionId })))
		.ToDictionary(x => x.Id, x => x.ParentVersionId);

	private static Guid Family(Guid id, IReadOnlyDictionary<Guid, Guid?> parents)
	{
		var seen = new HashSet<Guid> { id };
		while (parents.TryGetValue(id, out var parent) && parent.HasValue && parents.ContainsKey(parent.Value) && seen.Add(parent.Value))
			id = parent.Value;
		return id;
	}

	private static Task<T> ReadImmutableAsync<T>(StudentRecordRegistrationReadScope? scope, string key, Func<Task<T>> read) =>
		scope == null ? read() : scope.ReadImmutableAsync(key, read);

	public async Task<List<StudentRecordAdmissionOnboardingDto>> GetSummaryAsync(Guid studentId, Guid? yearId = null)
	{
		var enrollments = await enrollmentScope.GetQueryableAsync();
		var onboarding = await cases.GetQueryableAsync();
		var admission = await applications.GetQueryableAsync();
		var eventQuery = await events.GetQueryableAsync();
		var query = from e in enrollments
			join c in onboarding on (Guid?)e.Id equals c.StudentEnrollmentId
			join a in admission on c.ApplicationId equals a.Id
			where e.StudentId == studentId && e.TenantId == CurrentTenant.Id && c.TenantId == CurrentTenant.Id &&
				c.StudentId == studentId && c.AcademicYearId == e.AcademicYearId && c.Status != StudentOnboardingStatus.Cancelled &&
				a.TenantId == CurrentTenant.Id && (a.StudentId == studentId || a.EnrolledStudentId == studentId) &&
				(a.Status == AdmissionApplicationStatus.AdmissionFinalized || a.Status == AdmissionApplicationStatus.Enrolled) &&
				(!yearId.HasValue || e.AcademicYearId == yearId)
			orderby c.CreationTime descending, c.Id
			select new StudentRecordAdmissionOnboardingDto { ApplicationId = a.Id, ApplicationNumber = a.ApplicationNumber,
				AcademicYearId = e.AcademicYearId, FinalizedAt = a.FinalizedAt, OnboardingCaseId = c.Id,
				Status = c.Status.ToString(), ActivatedAt = eventQuery.Where(x => x.TenantId == CurrentTenant.Id && x.OnboardingCaseId == c.Id && x.EventType == "Activated")
					.OrderBy(x => x.CreationTime).Select(x => (DateTime?)x.CreationTime).FirstOrDefault() ??
					(e.OnboardingCaseId == c.Id ? (DateTime?)e.CreationTime : c.CompletedAt), CompletedAt = c.CompletedAt };
		var result = await AsyncExecuter.ToListAsync(query);
		var caseIds = result.Select(x => x.OnboardingCaseId).ToArray();
		var emailRequests = await LazyServiceProvider.LazyGetRequiredService<IRepository<StudentCredentialEmailRequest, Guid>>()
			.GetListAsync(x => x.TenantId == CurrentTenant.Id && Enumerable.Contains(caseIds, x.CaseId));
		foreach (var item in result)
		{
			var requests = emailRequests.Where(x => x.CaseId == item.OnboardingCaseId && x.RequiresSavedOwnerValidation()).ToList();
			item.CredentialsStatus = requests.Count == 0 ? "NotRequired" : requests.All(x => x.Status == "Sent") ? "Completed" :
				requests.Any(x => x.Status is "Failed" or "Cancelled") ? "Failed" : "Pending";
		}
		return result;
	}

	internal static Dictionary<string, JsonElement> ReadValues(AdmissionFormDto definition, string snapshot)
	{
		var raw = JsonSerializer.Deserialize<Dictionary<string, string>>(snapshot) ?? [];
		return definition.Sections.SelectMany(x => x.Fields).Where(x => raw.ContainsKey(x.Code))
			.ToDictionary(x => x.Code, x => ToTypedValue(raw[x.Code], x.FieldType, definition.Sections.First(s => s.Id == x.SectionId).IsRepeatable), StringComparer.OrdinalIgnoreCase);
	}
	internal static JsonElement ToTypedValue(string value, AdmissionFormFieldType type, bool repeatable = false)
	{
		if (repeatable)
		{
			try
			{
				var array = JsonSerializer.Deserialize<JsonElement>(value);
				return array.ValueKind == JsonValueKind.Array ? JsonSerializer.SerializeToElement(array.EnumerateArray().Select(item =>
					ToTypedValue(item.ValueKind == JsonValueKind.String ? item.GetString() ?? "" : item.GetRawText(), type)).ToArray()) : JsonSerializer.SerializeToElement(value);
			}
			catch (JsonException) { return JsonSerializer.SerializeToElement(value); }
		}
		if (type is AdmissionFormFieldType.MultiSelect or AdmissionFormFieldType.AddressGroup)
		{
			try { return JsonSerializer.Deserialize<JsonElement>(value); }
			catch (JsonException) { return JsonSerializer.SerializeToElement(value); }
		}
		if (type == AdmissionFormFieldType.Checkbox && bool.TryParse(value, out var boolean)) return JsonSerializer.SerializeToElement(boolean);
		if (type == AdmissionFormFieldType.Number && decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var number)) return JsonSerializer.SerializeToElement(number);
		return JsonSerializer.SerializeToElement(value);
	}
	private sealed class RegistrationRow
	{
		public Guid StudentId { get; set; }
		public Guid ApplicationId { get; set; }
		public string ApplicationNumber { get; set; } = "";
		public Guid AcademicYearId { get; set; }
		public Guid FormInstanceId { get; set; }
		public Guid FormDefinitionId { get; set; }
		public int FormVersion { get; set; }
		public Guid? OfferingFormId { get; set; }
		public Guid? InquiryId { get; set; }
		public Guid ApplicantId { get; set; }
		public Guid OfferingId { get; set; }
		public Guid CycleId { get; set; }
		public DateTime? FinalizedAt { get; set; }
		public Guid OnboardingCaseId { get; set; }
		public DateTime? ActivatedAt { get; set; }
		public DateTime? CompletedAt { get; set; }
		public StudentOnboardingStatus OnboardingStatus { get; set; }
	}
}
