using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Uow;
using Volo.Abp.Data;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

[Authorize]
public class AdmissionFormAppService(
	IRepository<AdmissionFormDefinition, Guid> formRepository,
	IRepository<AdmissionFormSectionDefinition, Guid> sectionRepository,
	IRepository<AdmissionFormFieldDefinition, Guid> fieldRepository,
	IRepository<AdmissionOffering, Guid> offeringRepository,
	IRepository<AdmissionApplication, Guid> applicationRepository,
	IRepository<AdmissionPublicInquiryLink, Guid> publicInquiryLinkRepository,
	AdmissionFormDataSourceRegistry dataSourceRegistry)
	: ApplicationService, IAdmissionFormAppService
{
	private static readonly IReadOnlyList<AdmissionFormFieldMetadataDto> FieldTypes =
	[
		new() { FieldType = AdmissionFormFieldType.Text, DisplayName = "Text", Description = "Single-line text.", SupportsBinding = true },
		new() { FieldType = AdmissionFormFieldType.Textarea, DisplayName = "Textarea", Description = "Multi-line text.", SupportsBinding = true },
		new() { FieldType = AdmissionFormFieldType.Number, DisplayName = "Number", Description = "Numeric value.", SupportsBinding = true },
		new() { FieldType = AdmissionFormFieldType.Email, DisplayName = "Email", Description = "Email address.", SupportsBinding = true },
		new() { FieldType = AdmissionFormFieldType.Phone, DisplayName = "Phone", Description = "Phone number.", SupportsBinding = true },
		new() { FieldType = AdmissionFormFieldType.Date, DisplayName = "Date", Description = "Calendar date.", SupportsBinding = true },
		new() { FieldType = AdmissionFormFieldType.Select, DisplayName = "Select", Description = "One option from a list.", SupportsOptions = true, SupportsBinding = true },
		new() { FieldType = AdmissionFormFieldType.MultiSelect, DisplayName = "Multi-select", Description = "Multiple options from a list.", SupportsOptions = true, SupportsBinding = true },
		new() { FieldType = AdmissionFormFieldType.Radio, DisplayName = "Radio", Description = "One option shown as radio buttons.", SupportsOptions = true },
		new() { FieldType = AdmissionFormFieldType.Checkbox, DisplayName = "Checkbox", Description = "Boolean choice.", SupportsBinding = true },
		new() { FieldType = AdmissionFormFieldType.File, DisplayName = "File", Description = "File placeholder for the upload integration.", SupportsBinding = false, IsRuntimeReady = false },
		new() { FieldType = AdmissionFormFieldType.AddressGroup, DisplayName = "Address group", Description = "Structured address group.", SupportsBinding = false },
		new() { FieldType = AdmissionFormFieldType.Static, DisplayName = "Static text", Description = "Non-input informational content.", SupportsBinding = false }
	];
	private static readonly string[] RuleOperators = [
		"Equals", "NotEquals", "Contains", "NotContains", "StartsWith", "EndsWith", "IsEmpty", "IsNotEmpty",
		"GreaterThan", "GreaterThanOrEqual", "LessThan", "LessThanOrEqual", "In", "NotIn"
	];

	private static void EnsureSupportedPurpose(AdmissionFormPurpose purpose)
	{
		if (purpose is not (AdmissionFormPurpose.Inquiry or AdmissionFormPurpose.Registration))
			throw new BusinessException(AdmissionFormErrorCodes.InvalidDefinition,
				"Only Inquiry and Registration forms are supported.");
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionForms.View)]
	public async Task<PagedResultDto<AdmissionFormDto>> GetListAsync(AdmissionFormListInput input)
	{
		var query = await formRepository.GetQueryableAsync();
		query = query.Where(form =>
			(form.Purpose == AdmissionFormPurpose.Inquiry || form.Purpose == AdmissionFormPurpose.Registration) &&
			(!input.Status.HasValue || form.Status == input.Status) &&
			(!input.Purpose.HasValue || form.Purpose == input.Purpose) &&
			(!input.Version.HasValue || form.Version == input.Version) &&
			(string.IsNullOrWhiteSpace(input.Search) || form.Name.Contains(input.Search) || form.Code.Contains(input.Search)));
		var sectionQuery = await sectionRepository.GetQueryableAsync();
		if (!string.IsNullOrEmpty(input.ColumnFilters))
		{
			var filterRows = AdmissionFormColumnFilters.Apply(query.Select(form => new AdmissionFormColumnFilterRow
			{
				Id = form.Id,
				Name = form.Name,
				Version = form.Version,
				SectionCount = sectionQuery.Count(section => section.FormDefinitionId == form.Id)
			}), input.ColumnFilters);
			query = query.Where(form => filterRows.Any(row => row.Id == form.Id));
		}
		var count = await AsyncExecuter.CountAsync(query);
		var rows = await AsyncExecuter.ToListAsync(query.OrderByDescending(form => form.CreationTime)
			.Skip(input.SkipCount).Take(input.MaxResultCount));
		var rowIds = rows.Select(form => form.Id).ToList();
		var sectionCounts = rowIds.Count == 0
			? new Dictionary<Guid, int>()
			: (await AsyncExecuter.ToListAsync(sectionQuery
				.Where(section => rowIds.Contains(section.FormDefinitionId))))
				.GroupBy(section => section.FormDefinitionId)
				.ToDictionary(group => group.Key, group => group.Count());
		var items = rows.Select(form =>
		{
			var dto = Map(form, [], []);
			dto.SectionCount = sectionCounts.GetValueOrDefault(form.Id);
			return dto;
		}).ToList();
		return new PagedResultDto<AdmissionFormDto>(count, items);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionForms.Manage)]
	public async Task<AdmissionFormNameAvailabilityDto> CheckNameAvailabilityAsync(string name, Guid? excludingFormId = null)
	{
		if (string.IsNullOrWhiteSpace(name)) return new() { IsAvailable = true };
		var excludingCode = excludingFormId.HasValue ? (await GetFormAsync(excludingFormId.Value)).Code : null;
		var conflict = await FindNameConflictAsync(name, excludingCode);
		return conflict is null
			? new() { IsAvailable = true }
			: new()
			{
				IsAvailable = false,
				ExistingStatus = conflict.Status,
				Message = AdmissionFormNameConflictMessage(name, conflict.Status)
			};
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionForms.View)]
	public async Task<AdmissionFormDto> GetAsync(Guid id) => await MapAsync(await GetFormAsync(id));

	// Only scoped staff intake owners call this; unpublished management data remains protected.
	internal async Task<AdmissionFormDto> GetPublishedIntakeAsync(Guid id)
	{
		var form = await GetFormAsync(id);
		if (form.Status != AdmissionFormStatus.Published || form.Purpose != AdmissionFormPurpose.Inquiry)
			throw new BusinessException(AdmissionApplicationErrorCodes.ConfigurationNotPublished);
		return await MapAsync(form);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionForms.View)]
	public Task<AdmissionFormDto> PreviewAsync(Guid id) => GetAsync(id);

	[Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionForms.ViewUsage)]
	public Task<PagedResultDto<AdmissionFormInheritanceSourceSummaryDto>> GetInheritanceSourcesAsync(Guid id, PagedResultRequestDto input) =>
		LazyServiceProvider.LazyGetRequiredService<AdmissionFormInheritanceService>().GetSourcesAsync(id, input);

	[Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionForms.Manage)]
	public Task<AdmissionFormInheritancePreviewDto> PreviewInheritanceAsync(AdmissionFormInheritancePreviewInput input) =>
		LazyServiceProvider.LazyGetRequiredService<AdmissionFormInheritanceService>().PreviewAsync(input);

	[Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionForms.View)]
	public Task<AdmissionFormInheritancePreviewDto> GetSavedInheritancePreviewAsync(Guid id, Guid inquiryFormDefinitionId) =>
		LazyServiceProvider.LazyGetRequiredService<AdmissionFormInheritanceService>().GetSavedPreviewAsync(id, inquiryFormDefinitionId);

	[Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionForms.Manage)]
	public async Task<AdmissionFormDto> CreateAsync(CreateUpdateAdmissionFormDto input)
	{
		await Deployment.LockAsync();
		EnsureSupportedPurpose(input.Purpose);
		await EnsureInheritanceSourcesNotDeletedAsync(input);
		await EnsureNameAvailableAsync(input.Name, null);
		AdmissionFormMetadataStore.ValidatePrintSettings(input.PrintSettings);
		AdmissionCoreFieldPolicy.PrepareNew(input);
		AdmissionCoreFieldPolicy.EnsureValid(input);
		AdmissionGenderChoices.NormalizeDraftDefinition(input);
		var id = GuidGenerator.Create();
		var code = AdmissionSettingsCode.ForCreate(input.Code, "FORM", id);
		await EnsureCodeAvailableAsync(code, null);
		var form = new AdmissionFormDefinition(id, CurrentTenant.Id, input.Name, code,
			input.LayoutType, description: input.Description, fieldsPerRow: input.FieldsPerRow, purpose: input.Purpose);
		AdmissionFormMetadataStore.WriteExperience(form, input);
		AdmissionFormMetadataStore.AddAudit(form, "Created", CurrentUser.Id);
		await formRepository.InsertAsync(form, autoSave: false);
		await ReplaceChildrenAsync(form.Id, input);
		await CurrentUnitOfWork!.SaveChangesAsync();
		return await MapAsync(form);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionForms.Manage)]
	public async Task<AdmissionFormDto> UpdateAsync(Guid id, CreateUpdateAdmissionFormDto input)
	{
		await Deployment.LockAsync();
		EnsureSupportedPurpose(input.Purpose);
		await EnsureInheritanceSourcesNotDeletedAsync(input);
		AdmissionFormMetadataStore.ValidatePrintSettings(input.PrintSettings);
		var form = await GetFormAsync(id);
		EnsureConcurrency(form, input.ConcurrencyStamp);
		await EnsureNameAvailableAsync(input.Name, form.Code);
		var experience = AdmissionFormMetadataStore.ReadExperience(form);
		input.CoreFieldPolicyVersion = experience.CoreFieldPolicyVersion;
		var lacksFieldMetadata = experience.Sections.Count == 0 && input.Sections.SelectMany(s => s.Fields)
			.Any(f => f.BindingType == AdmissionFormBindingType.Custom && !f.TemplateParentAttestation.HasValue);
		var savedDefinition = input.CoreFieldPolicyVersion.HasValue || lacksFieldMetadata ? await MapAsync(form) : null;
		if (input.CoreFieldPolicyVersion.HasValue)
			AdmissionCoreFieldPolicy.EnsureUnchanged(ToInput(savedDefinition!), input);
		AdmissionCoreFieldPolicy.EnsureValid(input, await GuaranteedInheritedCoreKeysAsync(input));
		AdmissionGenderChoices.NormalizeDraftDefinition(input);
		var code = AdmissionSettingsCode.ForUpdate(input.Code, form.Code);
		if ((form.ParentVersionId.HasValue || form.Version > 1) && input.Purpose != form.Purpose)
			throw new BusinessException(AdmissionFormErrorCodes.InvalidDefinition, "A version must keep the purpose of its existing form.");
		if ((form.ParentVersionId.HasValue || form.Version > 1) && !string.Equals(code, form.Code, StringComparison.Ordinal))
			throw new BusinessException(AdmissionFormErrorCodes.VersionCodeImmutable);
		if (!string.Equals(code, form.Code, StringComparison.Ordinal))
			await EnsureCodeAvailableAsync(code, id);
		form.UpdateDetails(input.Name, code, input.LayoutType, input.Description, input.FieldsPerRow, input.Purpose);
		AdmissionFormMetadataStore.WriteExperience(form, input,
			legacyFieldCodes: lacksFieldMetadata ? savedDefinition!.Sections.SelectMany(s => s.Fields).Select(f => f.Code) : null);
		AdmissionFormMetadataStore.AddAudit(form, "Updated", CurrentUser.Id);
		await ReplaceChildrenAsync(id, input);
		await formRepository.UpdateAsync(form, autoSave: false);
		await CurrentUnitOfWork!.SaveChangesAsync();
		return await MapAsync(form);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionForms.Manage)]
	public async Task<AdmissionFormDto> CloneAsync(Guid id, CloneAdmissionFormDto input)
	{
		await Deployment.LockAsync();
		var source = await GetFormAsync(id);
		EnsureSupportedPurpose(source.Purpose);
		var cloneId = GuidGenerator.Create();
		var code = AdmissionSettingsCode.ForCreate(input.Code, "FORM", cloneId);
		var name = string.IsNullOrWhiteSpace(input.Name) ? $"{source.Name} copy" : input.Name;
		await EnsureNameAvailableAsync(name, null);
		await EnsureCodeAvailableAsync(code, null);
		var clone = new AdmissionFormDefinition(cloneId, CurrentTenant.Id, name, code,
			source.LayoutType, description: input.Description ?? source.Description, fieldsPerRow: source.FieldsPerRow, purpose: source.Purpose);
		AdmissionFormMetadataStore.CopyExperience(source, clone);
		AdmissionFormMetadataStore.AddAudit(clone, "Cloned", CurrentUser.Id, $"Source form {source.Id}");
		await formRepository.InsertAsync(clone, autoSave: false);
		await CopyGovernedChildrenAsync(source, clone);
		await CurrentUnitOfWork!.SaveChangesAsync();
		return await MapAsync(clone);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionForms.CreateVersion)]
	public async Task<AdmissionFormDto> CreateNewVersionAsync(Guid id)
	{
		await Deployment.LockAsync();
		var source = await GetFormAsync(id);
		EnsureSupportedPurpose(source.Purpose);
		if (source.Status == AdmissionFormStatus.Draft) throw new BusinessException(AdmissionFormErrorCodes.VersionSourceRequired);
		var query = await formRepository.GetQueryableAsync();
		var versions = await AsyncExecuter.ToListAsync(query.Where(form => form.Code == source.Code));
		var existingDraft = versions.FirstOrDefault(form => form.Status == AdmissionFormStatus.Draft);
		if (existingDraft != null)
			throw new BusinessException(AdmissionFormErrorCodes.DraftAlreadyExists).WithData("DraftId", existingDraft.Id);
		var version = new AdmissionFormDefinition(GuidGenerator.Create(), CurrentTenant.Id, source.Name, source.Code,
			source.LayoutType, versions.Max(form => form.Version) + 1, source.Id, source.Description, source.FieldsPerRow, source.Purpose);
		AdmissionFormMetadataStore.CopyExperience(source, version);
		AdmissionInquiryVersionApproval.CopyLineage(source, version);
		AdmissionFormMetadataStore.AddAudit(version, "VersionCreated", CurrentUser.Id, $"Based on version {source.Version}");
		await formRepository.InsertAsync(version, autoSave: false);
		await CopyGovernedChildrenAsync(source, version);
		await CurrentUnitOfWork!.SaveChangesAsync();
		return await MapAsync(version);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionForms.Delete)]
	public Task DeleteAsync(Guid id, string? concurrencyStamp = null) =>
		LazyServiceProvider.LazyGetRequiredService<IAdmissionSettingsDeletionAppService>()
			.DeleteAsync(AdmissionSettingKind.Form, id, concurrencyStamp);

	[Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionForms.Archive)]
	public async Task<AdmissionFormDto> ArchiveAsync(Guid id, string? concurrencyStamp = null)
	{
		var form = await GetFormAsync(id);
		EnsureConcurrency(form, concurrencyStamp);
		form.Archive();
		AdmissionFormMetadataStore.AddAudit(form, "Archived", CurrentUser.Id);
		await formRepository.UpdateAsync(form, autoSave: true);
		return await MapAsync(form);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionForms.View)]
	public async Task<AdmissionFormValidationResultDto> ValidateAsync(Guid id)
	{
		var (validation, matchingVersion) = await ValidateDefinitionAsync(await GetFormAsync(id), checkPublishedVersion: true);
		if (matchingVersion.HasValue)
			validation.Errors.Add($"{AdmissionFormErrorCodes.VersionUnchanged}:{matchingVersion.Value}");
		return validation;
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionForms.Archive)]
	public async Task<AdmissionFormDto> RestoreAsync(Guid id, string? concurrencyStamp = null)
	{
		var form = await GetFormAsync(id);
		EnsureConcurrency(form, concurrencyStamp);
		if (form.Status != AdmissionFormStatus.Archived) throw new BusinessException(AdmissionFormErrorCodes.ArchivedRequired);
		await EnsureNameAvailableAsync(form.Name, form.Code);
		var (validation, _) = await ValidateDefinitionAsync(form);
		if (!validation.IsValid)
			throw new BusinessException(AdmissionFormErrorCodes.RestoreInvalidDefinition)
				.WithData("Errors", string.Join("; ", validation.Errors));
		form.Restore();
		AdmissionFormMetadataStore.AddAudit(form, "Restored", CurrentUser.Id);
		await formRepository.UpdateAsync(form, autoSave: true);
		return await MapAsync(form);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionForms.Archive)]
	public Task<AdmissionFormArchiveImpactDto> GetArchiveImpactAsync(Guid id) =>
		LazyServiceProvider.LazyGetRequiredService<AdmissionFormArchiveImpactService>().ReadAsync(id);

	[Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionForms.Publish)]
	public async Task<AdmissionPublicationImpactDto> GetPublicationImpactAsync(Guid id)
	{
		var form = await GetFormAsync(id);
		var result = await Deployment.FormAsync(form);
		var validation = await ValidateAsync(id);
		result.BlockingReasons.AddRange(validation.Errors.Except(result.BlockingReasons, StringComparer.Ordinal));
		return result;
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionForms.Publish)]
	[UnitOfWork(isTransactional: true)]
	public Task<AdmissionFormDto> ApplyVersionAsync(Guid id, ApplyAdmissionVersionDto input) =>
		PublishCoreAsync(id, input.ConcurrencyStamp, input);

	[Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionForms.Publish)]
	public Task<AdmissionFormDto> PublishAsync(Guid id, string? concurrencyStamp = null) =>
		PublishCoreAsync(id, concurrencyStamp, null);

	private AdmissionVersionDeploymentService Deployment => LazyServiceProvider.LazyGetRequiredService<AdmissionVersionDeploymentService>();
	private const string AppliedAdmittedDetails = "AppliedAdmittedDetails";

	private Task EnsureInheritanceSourcesNotDeletedAsync(CreateUpdateAdmissionFormDto input) =>
		Deployment.EnsureNoDeletedFormsAsync(input.Inheritance?.Sources?.Where(source => source != null)
			.Select(source => source.InquiryFormDefinitionId) ?? []);

	private async Task<AdmissionFormDto> PublishCoreAsync(Guid id, string? concurrencyStamp, ApplyAdmissionVersionDto? request)
	{
		await Deployment.LockAsync();
		var form = await GetFormAsync(id);
		if (request?.UpdateAdmittedStudentDetails.HasValue == true && form.Purpose != AdmissionFormPurpose.Registration)
			throw AdmissionVersionDeploymentService.Blocked("Choose a student audience only for a Registration form update.");
		var updateAdmittedDetails = request?.UpdateAdmittedStudentDetails ?? true;
		if (request != null && form.Status == AdmissionFormStatus.Published &&
			form.GetProperty<string>(AdmissionFormVersionFamilyService.AppliedReview) == request.ReviewToken)
		{
			if (form.GetProperty(AppliedAdmittedDetails, true) != updateAdmittedDetails)
				throw AdmissionVersionDeploymentService.Blocked("This version was published for a different student audience.");
			return await MapAsync(form);
		}
		EnsureConcurrency(form, concurrencyStamp);
		var (validation, matchingVersion) = await ValidateDefinitionAsync(form, checkPublishedVersion: true);
		if (!validation.IsValid) throw new BusinessException(AdmissionFormErrorCodes.InvalidDefinition).WithData("Errors", string.Join(";", validation.Errors));
		if (matchingVersion is int version)
			throw new BusinessException(AdmissionFormErrorCodes.VersionUnchanged)
				.WithData("Version", version)
				.WithData("Reason", $"This draft matches published v{version}. Make a change before publishing, or keep using v{version}.");
		if (request != null)
		{
			await Deployment.FormAsync(form, request);
			form.SetProperty(AdmissionFormVersionFamilyService.AppliedReview, request.ReviewToken);
			if (form.Purpose == AdmissionFormPurpose.Registration)
				form.SetProperty(AppliedAdmittedDetails, updateAdmittedDetails);
		}
		else if (form.Version > 1 && await Deployment.HasLinkedFormsAsync(form))
			throw AdmissionVersionDeploymentService.Blocked("Review changes and impact before applying this version to linked offerings.");
		if (form.Status == AdmissionFormStatus.Draft)
		{
			var fields = await GetFieldsAsync(id);
			var repairedCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			foreach (var field in fields)
			{
				var options = AdmissionGenderChoices.NormalizeDraftOptions(field.BindingType, field.BindingKey, field.FieldType, field.OptionsJson);
				if (options == field.OptionsJson) continue;
				field.UpdateDraftChoices(form, options, field.DefaultValue == "OPTION_3" ? "Other" : field.DefaultValue);
				repairedCodes.Add(field.Code);
				await fieldRepository.UpdateAsync(field, autoSave: false);
			}
			if (repairedCodes.Count > 0)
			{
				AdmissionFormMetadataStore.RepairDraftGenderTranslations(form, repairedCodes);
				foreach (var field in fields)
				{
					field.UpdateDraftRules(form, AdmissionGenderChoices.NormalizeRule(field.VisibilityRuleJson, repairedCodes),
						AdmissionGenderChoices.NormalizeRule(field.RequiredRuleJson, repairedCodes));
					await fieldRepository.UpdateAsync(field, autoSave: false);
				}
				foreach (var section in await GetSectionsAsync(id))
				{
					section.UpdateDraftRules(form, AdmissionGenderChoices.NormalizeRule(section.VisibilityRuleJson, repairedCodes),
						AdmissionGenderChoices.NormalizeRule(section.StepVisibilityRuleJson, repairedCodes));
					await sectionRepository.UpdateAsync(section, autoSave: false);
				}
			}
		}
		form.Publish(CurrentUser.Id);
		AdmissionFormMetadataStore.AddAudit(form, "Published", CurrentUser.Id);
		await formRepository.UpdateAsync(form, autoSave: true);
		return await MapAsync(form);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionForms.View)]
	public async Task<IReadOnlyList<AdmissionFormAuditEntryDto>> GetAuditAsync(Guid id)
	{
		var form = await GetFormAsync(id);
		var entries = AdmissionFormMetadataStore.ReadAudit(form).OrderByDescending(entry => entry.OccurredAt).ToList();
		var names = await LazyServiceProvider.LazyGetRequiredService<StudentJourneyActorReader>()
			.ReadAsync(entries.Select(entry => entry.ActorId));
		foreach (var entry in entries)
			entry.ActorName = entry.ActorId is Guid actorId ? names.GetValueOrDefault(actorId) : null;
		return entries;
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionForms.View)]
	public async Task<IReadOnlyList<AdmissionFormVersionSummaryDto>> GetVersionsAsync(Guid id)
	{
		var form = await GetFormAsync(id);
		var query = await formRepository.GetQueryableAsync();
		var versions = await AsyncExecuter.ToListAsync(query.Where(item => item.Code == form.Code).OrderByDescending(item => item.Version));
		return versions.Select(item => new AdmissionFormVersionSummaryDto
		{
			Id = item.Id, Version = item.Version, Status = item.Status, CreationTime = item.CreationTime,
			PublishedAt = item.PublishedAt, ParentVersionId = item.ParentVersionId
		}).ToList();
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionForms.View)]
	public async Task<AdmissionFormVersionComparisonDto> CompareVersionsAsync(Guid id, Guid otherId)
	{
		var from = await GetFormAsync(id);
		var to = await GetFormAsync(otherId);
		if (!string.Equals(from.Code, to.Code, StringComparison.OrdinalIgnoreCase))
			throw new BusinessException("Admissions.FormVersionMismatch", "Only versions of the same form can be compared.");
		var fromDto = await MapAsync(from);
		var toDto = await MapAsync(to);
		return AdmissionFormVersionComparer.CompareVersions(fromDto, toDto);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionForms.ViewUsage)]
	public async Task<AdmissionFormUsageDto> GetUsageAsync(Guid id)
	{
		await GetFormAsync(id);
		var offerings = await offeringRepository.GetQueryableAsync();
		var applications = await applicationRepository.GetQueryableAsync();
		var publicLinks = await publicInquiryLinkRepository.GetQueryableAsync();
		var offeringCount = await AsyncExecuter.CountAsync(offerings.Where(offering => offering.InquiryFormDefinitionId == id || offering.ApplicationFormDefinitionId == id));
		var applicationCount = await AsyncExecuter.CountAsync(applications.Where(application => application.FormDefinitionId == id));
		var publicLinkCount = await AsyncExecuter.CountAsync(publicLinks.Where(link => link.InquiryFormDefinitionId == id));
		return new AdmissionFormUsageDto { FormDefinitionId = id, OfferingCount = offeringCount, ApplicationCount = applicationCount, PublicLinkCount = publicLinkCount, CanDelete = offeringCount == 0 && applicationCount == 0 && publicLinkCount == 0 };
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionForms.View)]
	public Task<IReadOnlyList<AdmissionFormFieldMetadataDto>> GetFieldTypesAsync() => Task.FromResult(FieldTypes);

	[Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionForms.View)]
	public Task<IReadOnlyList<AdmissionFormSystemFieldMetadataDto>> GetSystemFieldsAsync() => Task.FromResult<IReadOnlyList<AdmissionFormSystemFieldMetadataDto>>(AdmissionFormBindingRegistry.Metadata.Values.ToList());

	[Authorize(ShikshaMitraSubmodulePermissions.Students.AdmissionForms.View)]
	public Task<IReadOnlyList<AdmissionFormDataSourceMetadataDto>> GetDataSourcesAsync() => Task.FromResult(AdmissionFormDataSourceRegistry.Metadata);

	public async Task<IReadOnlyList<AdmissionFormOptionDto>> GetOptionsAsync(string sourceKey, Guid? parentId = null, Guid? academicYearId = null,
		string? searchTerm = null, int skipCount = 0, int maxResultCount = 20, List<Guid>? selectedIds = null)
	{
		await LazyServiceProvider.LazyGetRequiredService<AdmissionFormOptionsAccessService>().EnsureReadAsync(sourceKey);
		return await dataSourceRegistry.GetOptionsAsync(sourceKey, parentId, academicYearId, searchTerm, skipCount, maxResultCount, selectedIds);
	}

	private static List<string> Compare(AdmissionFormDto from, AdmissionFormDto to)
		=> AdmissionFormVersionComparer.Compare(from, to);

	private async Task<(AdmissionFormValidationResultDto Validation, int? MatchingVersion)> ValidateDefinitionAsync(
		AdmissionFormDefinition form, bool checkPublishedVersion = false)
	{
		var id = form.Id;
		var sections = await GetSectionsAsync(id);
		var fields = (await GetFieldsAsync(id)).Select(field => AdmissionGenderChoices.ForValidation(field, form.Status)).ToList();
		var result = new AdmissionFormValidationResultDto();
		ValidateClassInterestQuestions(fields, result);
		ValidateApplicantNameMappings(form.Purpose, fields, result);
		var experience = AdmissionFormMetadataStore.ReadExperience(form);
		var inheritance = AdmissionFormInheritanceMetadataStore.ReadPolicy(form);
		var definition = Map(form, sections, fields);
		var validateAddresses = form.Status == AdmissionFormStatus.Draft &&
			form.Purpose is AdmissionFormPurpose.Inquiry or AdmissionFormPurpose.Registration;
		var coreInput = ToInput(definition);
		result.Errors.AddRange(AdmissionCoreFieldPolicy.Validate(coreInput, await GuaranteedInheritedCoreKeysAsync(coreInput)));
		var usesInheritedFields = inheritance?.Enabled == true && inheritance.Sources.Count > 0;
		if (form.Purpose == AdmissionFormPurpose.Inquiry)
			result.Errors.AddRange(AdmissionInquiryConfiguredFields.Validate(fields, sections,
				sections.Where(section => experience.Sections.GetValueOrDefault(section.Code)?.IsRepeatable == true).Select(section => section.Id).ToHashSet()));
		if (experience.SupportedLanguages.Count == 0 || !experience.SupportedLanguages.Contains(experience.DefaultLanguage, StringComparer.OrdinalIgnoreCase)) result.Errors.Add("Admissions.FormInvalidLanguages");
		if (experience.SupportedLanguages.Count > 10 || experience.SupportedLanguages.Any(language => !Regex.IsMatch(language, "^[a-z]{2,3}(-[a-z0-9]{2,8})?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))) result.Errors.Add("Admissions.FormInvalidLanguages");
		if (sections.Count == 0 && !usesInheritedFields) result.Errors.Add(AdmissionFormErrorCodes.NoSections);
		if (sections.GroupBy(section => section.Code, StringComparer.OrdinalIgnoreCase).Any(group => group.Count() > 1)) result.Errors.Add("Admissions.FormDuplicateSectionCode");
		if (sections.Any(section => !Regex.IsMatch(section.Code, "^[A-Z][A-Z0-9_-]*$", RegexOptions.CultureInvariant))) result.Errors.Add("Admissions.FormInvalidSectionCode");
		if (form.LayoutType == AdmissionFormLayoutType.Stepper && !usesInheritedFields)
		{
			var steps = sections.GroupBy(section => section.StepId ?? section.Id).Select(group => group.First()).ToList();
			if (steps.Count < 2) result.Errors.Add("Admissions.FormStepperRequiresTwoSteps");
			var stepCodes = steps.Select(step => step.StepCode ?? step.Code).ToList();
			if (stepCodes.Any(code => !Regex.IsMatch(code, "^[A-Z][A-Z0-9_-]*$", RegexOptions.CultureInvariant))) result.Errors.Add("Admissions.FormInvalidStepCode");
			if (stepCodes.GroupBy(code => code, StringComparer.OrdinalIgnoreCase).Any(group => group.Count() > 1)) result.Errors.Add("Admissions.FormDuplicateStepCode");
		}
		if (fields.Count == 0 && !usesInheritedFields) result.Errors.Add("Admissions.FormNoFields");
		if (fields.GroupBy(field => field.Code, StringComparer.OrdinalIgnoreCase).Any(group => group.Count() > 1)) result.Errors.Add(AdmissionFormErrorCodes.DuplicateFieldCode);
		if (fields.Any(field => !Regex.IsMatch(field.Code, "^[A-Z][A-Z0-9_-]*$", RegexOptions.CultureInvariant))) result.Errors.Add("Admissions.FormInvalidFieldCode");
		var fieldCodes = fields.Select(field => field.Code).ToHashSet(StringComparer.OrdinalIgnoreCase);
		var ruleFieldCodes = form.Status == AdmissionFormStatus.Draft
			? fields.Where(field => IsRuleAnswerFieldType(field.FieldType)).Select(field => field.Code).ToHashSet(StringComparer.OrdinalIgnoreCase)
			: fieldCodes;
		var choiceRuleOptions = form.Status == AdmissionFormStatus.Draft ? ManualChoiceRuleOptions(fields) : null;
		var boundKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		foreach (var section in sections)
		{
			ValidateRule(section.VisibilityRuleJson, ruleFieldCodes, $"Section:{section.Code}", result, choiceRuleOptions: choiceRuleOptions);
			if (experience.Sections.TryGetValue(section.Code, out var sectionExperience) && sectionExperience.IsRepeatable)
			{
				if (sectionExperience.MinEntries < 0 || sectionExperience.MaxEntries < Math.Max(1, sectionExperience.MinEntries) || sectionExperience.MaxEntries > 25)
					result.Errors.Add($"Admissions.FormInvalidRepeatRange:{section.Code}");
				if (fields.Any(field => field.SectionId == section.Id && field.BindingType == AdmissionFormBindingType.System))
					result.Errors.Add($"Admissions.FormRepeatableSystemBinding:{section.Code}");
			}
		}
		foreach (var step in sections.GroupBy(section => section.StepId ?? section.Id).Select(group => group.First()))
			ValidateRule(step.StepVisibilityRuleJson, ruleFieldCodes, $"Step:{step.StepCode ?? step.Code}", result, choiceRuleOptions: choiceRuleOptions);
		foreach (var field in fields)
		{
			if (form.Purpose != AdmissionFormPurpose.Inquiry && field.BindingKey?.StartsWith("Inquiry.", StringComparison.OrdinalIgnoreCase) == true)
				result.Errors.Add($"{AdmissionFormErrorCodes.InvalidSystemBinding}:{field.Code}");
			var fieldMetadata = FieldTypes.FirstOrDefault(metadata => metadata.FieldType == field.FieldType);
			if (fieldMetadata is null) result.Errors.Add($"{AdmissionFormErrorCodes.InvalidFieldType}:{field.Code}");
			else if (!fieldMetadata.IsRuntimeReady) result.Errors.Add($"UnsupportedRuntimeField:{field.Code}");
			if (field.FieldType == AdmissionFormFieldType.Static)
			{
				if (form.Status == AdmissionFormStatus.Draft)
				{
					ValidateRule(field.VisibilityRuleJson, ruleFieldCodes, field.Code, result, choiceRuleOptions: choiceRuleOptions);
					ValidateRule(field.RequiredRuleJson, ruleFieldCodes, $"Required:{field.Code}", result, choiceRuleOptions: choiceRuleOptions);
				}
				continue;
			}
			if (field.BindingType == AdmissionFormBindingType.System)
			{
				if (string.IsNullOrWhiteSpace(field.BindingKey) || !AdmissionFormBindingRegistry.Metadata.TryGetValue(field.BindingKey, out var metadata)) result.Errors.Add($"{AdmissionFormErrorCodes.InvalidSystemBinding}:{field.Code}");
				else if (metadata.FieldType != field.FieldType) result.Errors.Add($"{AdmissionFormErrorCodes.InvalidBinding}:{field.Code}");
				else if (!boundKeys.Add(field.BindingKey)) result.Errors.Add($"{AdmissionFormErrorCodes.DuplicateSystemBinding}:{field.Code}");
			}
			else if (field.BindingType != AdmissionFormBindingType.Custom || string.IsNullOrWhiteSpace(field.BindingKey)) result.Errors.Add($"{AdmissionFormErrorCodes.InvalidBinding}:{field.Code}");
			if (field.FieldType is AdmissionFormFieldType.Select or AdmissionFormFieldType.MultiSelect or AdmissionFormFieldType.Radio) ValidateOptions(field, fieldCodes, result);
			ValidateRule(field.VisibilityRuleJson, ruleFieldCodes, field.Code, result, choiceRuleOptions: choiceRuleOptions);
			ValidateRule(field.RequiredRuleJson, ruleFieldCodes, $"Required:{field.Code}", result, choiceRuleOptions: choiceRuleOptions);
			ValidateValidationJson(field.ValidationJson, field.Code, fieldCodes, result, validateAddressReferences: !validateAddresses);
		}
		ValidateDependencyCycles(fields, result);
		var addressErrors = validateAddresses
			? AdmissionFormAddressValidation.Validate(definition).Select(issue => issue.Code).ToList()
			: [];
		if (inheritance?.Enabled == true)
		{
			var inheritanceIssues = await LazyServiceProvider.LazyGetRequiredService<AdmissionFormInheritanceService>().ValidatePolicyAsync(id, validateAddresses);
			foreach (var issue in inheritanceIssues)
			{
				if (AdmissionFormAddressValidation.IsAddressError(issue.Code)) addressErrors.Add(issue.Code);
				else result.Errors.Add($"{AdmissionFormInheritanceErrorCodes.IncompatibleSource}:{issue.Message}");
			}
		}
		result.Errors.AddRange(addressErrors.Distinct(StringComparer.Ordinal));
		var matchingVersion = checkPublishedVersion && result.IsValid && form.Status == AdmissionFormStatus.Draft
			? await FindMatchingPublishedVersionAsync(definition, result)
			: null;
		return (result, matchingVersion);
	}

	private async Task<int?> FindMatchingPublishedVersionAsync(AdmissionFormDto draft, AdmissionFormValidationResultDto validation)
	{
		var query = await formRepository.GetQueryableAsync();
		var latest = await AsyncExecuter.FirstOrDefaultAsync(query
			.Where(form => form.Code == draft.Code && form.Status == AdmissionFormStatus.Published)
			.OrderByDescending(form => form.Version));
		if (latest is null) return null;
		if (latest.Version > draft.Version)
		{
			validation.Errors.Add(AdmissionVersionDeploymentService.NewerFormPublished);
			return null;
		}

		return Compare(await MapAsync(latest), draft).Count == 0 ? latest.Version : null;
	}

	internal static void ValidateClassInterestQuestions(IEnumerable<AdmissionFormFieldDefinition> fields, AdmissionFormValidationResultDto result)
	{
		var questions = fields.Where(field => field.FieldType != AdmissionFormFieldType.Static && AdmissionClassInterestQuestion.Matches(field.Code, field.Label, field.BindingType, field.BindingKey, field.OptionsJson)).ToList();
		if (questions.Count > 1) result.Errors.Add(AdmissionClassInterestQuestion.DuplicateMessage);
		if (questions.Any(field => !AdmissionClassInterestQuestion.IsConfigured(field.FieldType, field.OptionsJson)))
			result.Errors.Add(AdmissionClassInterestQuestion.ConfigurationMessage);
	}

	internal static void ValidateApplicantNameMappings(AdmissionFormPurpose purpose, IEnumerable<AdmissionFormFieldDefinition> fields,
		AdmissionFormValidationResultDto result)
	{
		if (purpose != AdmissionFormPurpose.Registration) return;
		var mapped = fields.Where(field => field.BindingType == AdmissionFormBindingType.System && field.FieldType != AdmissionFormFieldType.Static).ToList();
		if (mapped.Any(field => !field.ReadOnly && string.Equals(field.BindingKey, "Applicant.Name", StringComparison.OrdinalIgnoreCase)) &&
			mapped.Any(field => new[] { "Applicant.FirstName", "Applicant.MiddleName", "Applicant.LastName" }.Contains(field.BindingKey, StringComparer.OrdinalIgnoreCase)))
			result.Errors.Add("Use either a writable full student name or separate student name fields before publishing.");
	}

	internal static void ValidateOptions(AdmissionFormFieldDefinition field, HashSet<string> knownFields, AdmissionFormValidationResultDto result)
	{
		if (field.BindingType == AdmissionFormBindingType.System && field.BindingKey == "Inquiry.ParentRelationship" &&
			!AdmissionInquiryConfiguredFields.HasPrimaryContactChoices(field.OptionsJson))
		{
			result.Errors.Add($"{AdmissionFormErrorCodes.InvalidOptions}:{field.Code}");
			return;
		}
		if (string.IsNullOrWhiteSpace(field.OptionsJson)) { result.Errors.Add($"{AdmissionFormErrorCodes.InvalidOptions}:{field.Code}"); return; }
		try
		{
			using var document = JsonDocument.Parse(field.OptionsJson);
			var root = document.RootElement;
			if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("source", out var source) && source.ValueKind == JsonValueKind.String)
			{
				if (!AdmissionFormDataSourceRegistry.IsAllowed(source.GetString())) result.Errors.Add($"{AdmissionFormErrorCodes.InvalidOptions}:{field.Code}");
				if (root.TryGetProperty("parentField", out var parentField) && parentField.ValueKind == JsonValueKind.String && !knownFields.Contains(parentField.GetString() ?? string.Empty)) result.Errors.Add($"{AdmissionFormErrorCodes.InvalidRuleReference}:{field.Code}");
				return;
			}
			if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() == 0)
			{
				result.Errors.Add($"{AdmissionFormErrorCodes.InvalidOptions}:{field.Code}");
				return;
			}
			var values = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			foreach (var option in root.EnumerateArray())
			{
				var value = option.ValueKind == JsonValueKind.String
					? option.GetString()
					: option.ValueKind == JsonValueKind.Object && option.TryGetProperty("value", out var valueProperty) && valueProperty.ValueKind == JsonValueKind.String
						? valueProperty.GetString()
						: null;
				if (string.IsNullOrWhiteSpace(value) || !values.Add(value)) result.Errors.Add($"{AdmissionFormErrorCodes.InvalidOptions}:{field.Code}");
				if (field.BindingType == AdmissionFormBindingType.System && field.BindingKey == "Applicant.Gender" && value is not ("Male" or "Female" or "Other"))
					result.Errors.Add($"{AdmissionFormErrorCodes.InvalidOptions}:{field.Code}");
				if (option.ValueKind == JsonValueKind.Object && option.TryGetProperty("label", out var labelProperty) &&
					(labelProperty.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(labelProperty.GetString())))
					result.Errors.Add($"{AdmissionFormErrorCodes.InvalidOptions}:{field.Code}");
			}
		}
		catch (JsonException) { result.Errors.Add($"{AdmissionFormErrorCodes.InvalidOptions}:{field.Code}"); }
	}

	internal static bool IsRuleAnswerFieldType(AdmissionFormFieldType type) =>
		type != AdmissionFormFieldType.Static && FieldTypes.Any(field => field.FieldType == type && field.IsRuntimeReady);

	internal static Dictionary<string, HashSet<string>> ManualChoiceRuleOptions(IEnumerable<AdmissionFormFieldDefinition> fields)
	{
		var result = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
		foreach (var field in fields.Where(field => field.FieldType is AdmissionFormFieldType.Select or AdmissionFormFieldType.Radio))
		{
			// Dynamic sources have no inline options to validate against.
			if (AdmissionFormMasterDataValidator.TrySource(AdmissionAcademicFormOptions.OptionsJson(field.Code, field.FieldType, field.OptionsJson), out _, out _)) continue;
			var options = AdmissionApplicationFormValidator.ReadOptions(field);
			if (options.Count > 0) result.TryAdd(field.Code, options.ToHashSet(StringComparer.OrdinalIgnoreCase));
		}
		return result;
	}

	internal static void ValidateRule(string? rule, HashSet<string> knownFields, string owner, AdmissionFormValidationResultDto result,
		bool allowRuntimeConstants = false, IReadOnlyDictionary<string, HashSet<string>>? choiceRuleOptions = null)
	{
		if (string.IsNullOrWhiteSpace(rule)) return;
		try { using var document = JsonDocument.Parse(rule); ValidateRuleNode(document.RootElement, knownFields, owner, result, allowRuntimeConstants, choiceRuleOptions); }
		catch (Exception exception) when (exception is JsonException or InvalidOperationException) { result.Errors.Add($"InvalidRuleJson:{owner}"); }
	}

	private static void ValidateRuleNode(JsonElement node, HashSet<string> knownFields, string owner, AdmissionFormValidationResultDto result,
		bool allowRuntimeConstants, IReadOnlyDictionary<string, HashSet<string>>? choiceRuleOptions)
	{
		if (node.ValueKind != JsonValueKind.Object)
		{
			result.Errors.Add($"InvalidRuleJson:{owner}");
			return;
		}
		if (node.TryGetProperty("conditions", out var conditions))
		{
			if (conditions.ValueKind != JsonValueKind.Array)
			{
				result.Errors.Add($"InvalidRuleJson:{owner}");
				return;
			}
			if (!node.TryGetProperty("operator", out var groupOperator) || !new[] { "ALL", "ANY" }.Contains(groupOperator.GetString(), StringComparer.OrdinalIgnoreCase) ||
				(!allowRuntimeConstants && conditions.GetArrayLength() == 0)) result.Errors.Add($"InvalidRuleOperator:{owner}");
			foreach (var condition in conditions.EnumerateArray()) ValidateRuleNode(condition, knownFields, owner, result, allowRuntimeConstants, choiceRuleOptions);
			return;
		}
		var field = node.TryGetProperty("field", out var fieldProperty) ? fieldProperty.GetString() : null;
		var operatorName = node.TryGetProperty("operator", out var operatorProperty) ? operatorProperty.GetString() : null;
		if (string.IsNullOrWhiteSpace(field) || !knownFields.Contains(field)) result.Errors.Add($"{AdmissionFormErrorCodes.InvalidRuleReference}:{owner}");
		if (string.IsNullOrWhiteSpace(operatorName) || !RuleOperators.Contains(operatorName, StringComparer.OrdinalIgnoreCase)) result.Errors.Add($"InvalidRuleOperator:{owner}");
		if (!string.Equals(operatorName, "IsEmpty", StringComparison.OrdinalIgnoreCase) && !string.Equals(operatorName, "IsNotEmpty", StringComparison.OrdinalIgnoreCase) && !node.TryGetProperty("value", out _)) result.Errors.Add($"InvalidRuleValue:{owner}");
		else if (field != null && choiceRuleOptions?.TryGetValue(field, out var options) == true &&
			node.TryGetProperty("value", out var value) && !IsValidChoiceRuleValue(operatorName, value, options))
			result.Errors.Add($"InvalidRuleValue:{owner}");
	}

	private static bool IsValidChoiceRuleValue(string? operation, JsonElement value, HashSet<string> options)
	{
		var text = value.ValueKind == JsonValueKind.String ? value.GetString() ?? string.Empty : value.ToString();
		if (string.Equals(operation, "Equals", StringComparison.OrdinalIgnoreCase) || string.Equals(operation, "NotEquals", StringComparison.OrdinalIgnoreCase))
			return string.IsNullOrWhiteSpace(text) || options.Contains(text);
		if (!string.Equals(operation, "In", StringComparison.OrdinalIgnoreCase) && !string.Equals(operation, "NotIn", StringComparison.OrdinalIgnoreCase))
			return true;
		var values = value.ValueKind == JsonValueKind.Array
			? value.EnumerateArray().Select(item => item.ValueKind == JsonValueKind.String ? item.GetString() ?? string.Empty : item.ToString())
			: text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
		return values.All(option => options.Contains(option));
	}

	private static void ValidateJsonObject(string? json, string owner, AdmissionFormValidationResultDto result)
	{
		if (string.IsNullOrWhiteSpace(json)) return;
		try { using var document = JsonDocument.Parse(json); if (document.RootElement.ValueKind != JsonValueKind.Object) result.Errors.Add($"InvalidJson:{owner}"); }
		catch (JsonException) { result.Errors.Add($"InvalidJson:{owner}"); }
	}

	internal static void ValidateValidationJson(string? json, string code, HashSet<string> knownFields, AdmissionFormValidationResultDto result,
		bool validateAddressReferences = true)
	{
		if (string.IsNullOrWhiteSpace(json)) return;
		try
		{
			using var document = JsonDocument.Parse(json);
			var root = document.RootElement;
			if (root.ValueKind != JsonValueKind.Object) { result.Errors.Add($"{AdmissionFormErrorCodes.InvalidValidationRule}:{code}"); return; }
			if (root.TryGetProperty("disableFuture", out var disableFuture) && disableFuture.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
				result.Errors.Add($"{AdmissionFormErrorCodes.InvalidValidationRule}:{code}");
			if (root.TryGetProperty("min", out var min) && root.TryGetProperty("max", out var max) && min.TryGetDecimal(out var minValue) && max.TryGetDecimal(out var maxValue) && minValue > maxValue)
				result.Errors.Add($"{AdmissionFormErrorCodes.InvalidValidationRule}:{code}");
			if (root.TryGetProperty("minLength", out var minLength) && root.TryGetProperty("maxLength", out var maxLength) && minLength.TryGetInt32(out var minLengthValue) && maxLength.TryGetInt32(out var maxLengthValue) && minLengthValue > maxLengthValue)
				result.Errors.Add($"{AdmissionFormErrorCodes.InvalidValidationRule}:{code}");
			if (root.TryGetProperty("regex", out var regex) && regex.ValueKind == JsonValueKind.String)
				try { _ = new Regex(regex.GetString() ?? string.Empty); } catch (ArgumentException) { result.Errors.Add($"{AdmissionFormErrorCodes.InvalidValidationRule}:{code}"); }
			if (root.TryGetProperty("minDate", out var minDate) && root.TryGetProperty("maxDate", out var maxDate) && DateTimeOffset.TryParse(minDate.GetString(), out var minDateValue) && DateTimeOffset.TryParse(maxDate.GetString(), out var maxDateValue) && minDateValue.Date > maxDateValue.Date)
				result.Errors.Add($"{AdmissionFormErrorCodes.InvalidValidationRule}:{code}");
			ValidateFieldFormat(root, code, knownFields, result, validateAddressReferences);
		}
		catch (JsonException) { result.Errors.Add($"{AdmissionFormErrorCodes.InvalidValidationRule}:{code}"); }
	}

	private static void ValidateFieldFormat(JsonElement root, string code, HashSet<string> knownFields, AdmissionFormValidationResultDto result,
		bool validateAddressReferences)
	{
		if (!root.TryGetProperty("format", out var formatProperty)) return;
		if (formatProperty.ValueKind != JsonValueKind.String) { result.Errors.Add($"{AdmissionFormErrorCodes.InvalidValidationRule}:{code}"); return; }
		var format = formatProperty.GetString();
		if (!new[] { "email", "phone", "aadhaar", "pan", "pincode", "country", "state", "city", "photo" }.Contains(format, StringComparer.OrdinalIgnoreCase))
		{
			result.Errors.Add($"{AdmissionFormErrorCodes.InvalidValidationRule}:{code}");
			return;
		}
		if (!validateAddressReferences && (format is "state" or "city")) return;
		if (string.Equals(format, "state", StringComparison.OrdinalIgnoreCase) || string.Equals(format, "city", StringComparison.OrdinalIgnoreCase))
			ValidateFieldReference(root, "countryField", code, knownFields, result);
		if (string.Equals(format, "city", StringComparison.OrdinalIgnoreCase))
			ValidateFieldReference(root, "stateField", code, knownFields, result);
	}

	private static void ValidateFieldReference(JsonElement root, string propertyName, string code, HashSet<string> knownFields, AdmissionFormValidationResultDto result)
	{
		if (!root.TryGetProperty(propertyName, out var property) || property.ValueKind != JsonValueKind.String ||
			string.IsNullOrWhiteSpace(property.GetString()) || !knownFields.Contains(property.GetString()!))
			result.Errors.Add($"{AdmissionFormErrorCodes.InvalidRuleReference}:{code}");
	}

	internal static void ValidateDependencyCycles(IEnumerable<AdmissionFormFieldDefinition> fields, AdmissionFormValidationResultDto result)
	{
		var graph = fields.Select(field => field.Code).Distinct(StringComparer.OrdinalIgnoreCase)
			.ToDictionary(code => code, _ => new HashSet<string>(StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase);
		foreach (var field in fields)
		{
			CollectDependencies(field.VisibilityRuleJson, field.Code, graph);
			CollectDependencies(field.RequiredRuleJson, field.Code, graph);
		}
		var visiting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		foreach (var code in graph.Keys)
			if (HasCycle(code, graph, visiting, visited)) { result.Errors.Add(AdmissionFormErrorCodes.DependencyCycle); return; }
	}

	private static void CollectDependencies(string? rule, string owner, Dictionary<string, HashSet<string>> graph)
	{
		if (string.IsNullOrWhiteSpace(rule)) return;
		try
		{
			using var document = JsonDocument.Parse(rule);
			CollectDependencyNode(document.RootElement, owner, graph);
		}
		catch (JsonException) { }
	}

	private static void CollectDependencyNode(JsonElement node, string owner, Dictionary<string, HashSet<string>> graph)
	{
		if (node.ValueKind != JsonValueKind.Object) return;
		if (node.TryGetProperty("field", out var field) && field.ValueKind == JsonValueKind.String && graph.ContainsKey(field.GetString() ?? string.Empty)) graph[owner].Add(field.GetString()!);
		if (node.TryGetProperty("conditions", out var conditions) && conditions.ValueKind == JsonValueKind.Array)
			foreach (var condition in conditions.EnumerateArray()) CollectDependencyNode(condition, owner, graph);
	}

	private static bool HasCycle(string code, Dictionary<string, HashSet<string>> graph, HashSet<string> visiting, HashSet<string> visited)
	{
		if (visiting.Contains(code)) return true;
		if (!visited.Add(code)) return false;
		visiting.Add(code);
		foreach (var dependency in graph[code]) if (HasCycle(dependency, graph, visiting, visited)) return true;
		visiting.Remove(code);
		return false;
	}

	private async Task ReplaceChildrenAsync(Guid formId, CreateUpdateAdmissionFormDto input)
	{
		foreach (var field in await GetFieldsAsync(formId)) await fieldRepository.DeleteAsync(field, autoSave: false);
		foreach (var section in await GetSectionsAsync(formId)) await sectionRepository.DeleteAsync(section, autoSave: false);
		foreach (var sectionInput in input.Sections)
		{
			var sectionId = GuidGenerator.Create();
			await sectionRepository.InsertAsync(new AdmissionFormSectionDefinition(sectionId, formId, sectionInput.Code, sectionInput.Name, sectionInput.DisplayOrder, sectionInput.VisibilityRuleJson,
				sectionInput.StepId, sectionInput.StepCode, sectionInput.StepName, sectionInput.StepDisplayOrder, sectionInput.StepVisibilityRuleJson), autoSave: false);
			foreach (var field in sectionInput.Fields) await fieldRepository.InsertAsync(CreateField(formId, sectionId, field), autoSave: false);
		}
	}

	private async Task<HashSet<string>> GuaranteedInheritedCoreKeysAsync(CreateUpdateAdmissionFormDto input)
	{
		var guaranteed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		if (input.Inheritance?.Enabled != true || input.Inheritance.Sources.Count == 0) return guaranteed;
		var sourceReader = LazyServiceProvider.LazyGetRequiredService<AdmissionFormInheritanceService>();
		var sources = new List<AdmissionFormDto>();
		foreach (var source in input.Inheritance.Sources) sources.Add(await sourceReader.ReadDefinitionAsync(source.InquiryFormDefinitionId));
		foreach (var key in new[] { "Applicant.DateOfBirth", "Applicant.Gender" })
			if (sources.All(source => AdmissionCoreFieldPolicy.IsGuaranteed(source, key))) guaranteed.Add(key);
		return guaranteed;
	}

	private async Task CopyGovernedChildrenAsync(AdmissionFormDefinition source, AdmissionFormDefinition target)
	{
		var draft = ToInput(await MapAsync(source));
		AdmissionCoreFieldPolicy.PrepareNew(draft, await GuaranteedInheritedCoreKeysAsync(draft));
		AdmissionCoreFieldPolicy.UpgradeDraft(draft);
		AdmissionFormMetadataStore.WriteExperience(target, draft, copyingDefinition: true);
		await ReplaceChildrenAsync(target.Id, draft);
	}

	private static CreateUpdateAdmissionFormDto ToInput(AdmissionFormDto definition) =>
		JsonSerializer.Deserialize<CreateUpdateAdmissionFormDto>(JsonSerializer.Serialize(definition))!;
	private AdmissionFormFieldDefinition CreateField(Guid formId, Guid sectionId, CreateUpdateAdmissionFormFieldDto input) => new(GuidGenerator.Create(), formId, sectionId, input.Code, input.Label, input.FieldType, input.BindingType, input.BindingKey, input.Required, input.ReadOnly, input.DisplayOrder, input.Placeholder, input.HelpText, input.DefaultValue, input.ValidationJson, input.VisibilityRuleJson, input.OptionsJson, input.RequiredRuleJson);
	private async Task EnsureNameAvailableAsync(string name, string? excludingCode)
	{
		var conflict = await FindNameConflictAsync(name, excludingCode);
		if (conflict is not null)
			throw new BusinessException(AdmissionFormErrorCodes.NameAlreadyExists,
				AdmissionFormNameConflictMessage(name, conflict.Status));
	}
	private async Task<AdmissionFormDefinition?> FindNameConflictAsync(string name, string? excludingCode)
	{
		var normalizedName = name.Trim().ToLowerInvariant();
		var query = await formRepository.GetQueryableAsync();
		var matching = await AsyncExecuter.ToListAsync(query.Where(form =>
			form.Name.Trim().ToLower() == normalizedName &&
			(excludingCode == null || form.Code != excludingCode)));
		return matching
			.OrderBy(form => form.Status == AdmissionFormStatus.Archived ? 1 : 0)
			.FirstOrDefault();
	}
	private static string AdmissionFormNameConflictMessage(string name, AdmissionFormStatus status)
	{
		var location = status == AdmissionFormStatus.Archived ? "Archived" : "Current";
		return $"A form named '{name.Trim()}' already exists in {location} forms. Use a different name or create a new version of the existing form.";
	}
	private async Task EnsureCodeAvailableAsync(string code, Guid? excludingId) { var normalized = code.Trim().ToUpperInvariant(); var query = await formRepository.GetQueryableAsync(); if (await AsyncExecuter.AnyAsync(query.Where(form => form.Code == normalized && (!excludingId.HasValue || form.Id != excludingId.Value)))) throw new BusinessException(AdmissionFormErrorCodes.CodeAlreadyExists); }
	private async Task<AdmissionFormDefinition> GetFormAsync(Guid id) => await formRepository.FindAsync(id) ?? throw new EntityNotFoundException(typeof(AdmissionFormDefinition), id);
	private async Task<List<AdmissionFormSectionDefinition>> GetSectionsAsync(Guid id) => await AsyncExecuter.ToListAsync((await sectionRepository.GetQueryableAsync()).Where(section => section.FormDefinitionId == id).OrderBy(section => section.DisplayOrder));
	private async Task<List<AdmissionFormFieldDefinition>> GetFieldsAsync(Guid id) => await AsyncExecuter.ToListAsync((await fieldRepository.GetQueryableAsync()).Where(field => field.FormDefinitionId == id).OrderBy(field => field.DisplayOrder));
	internal async Task<AdmissionFormDto> MapAsync(AdmissionFormDefinition form)
	{
		var fields = await GetFieldsAsync(form.Id);
		return MapWithRequiredRules(form, await GetSectionsAsync(form.Id), fields);
	}

	private static AdmissionFormDto MapWithRequiredRules(AdmissionFormDefinition form, List<AdmissionFormSectionDefinition> sections, List<AdmissionFormFieldDefinition> fields)
	{
		var dto = Map(form, sections, fields);
		var rules = fields.ToDictionary(field => field.Code, field => field.RequiredRuleJson, StringComparer.OrdinalIgnoreCase);
		foreach (var field in dto.Sections.SelectMany(section => section.Fields))
			if (rules.TryGetValue(field.Code, out var rule)) field.RequiredRuleJson = rule;
		return dto;
	}
	internal static AdmissionFormDto Map(AdmissionFormDefinition form, List<AdmissionFormSectionDefinition> sections, List<AdmissionFormFieldDefinition> fields)
	{
		var experience = AdmissionFormMetadataStore.ReadExperience(form);
		var identities = AdmissionFormInheritanceMetadataStore.ReadIdentities(form);
		return new AdmissionFormDto
		{
			Id = form.Id, Name = form.Name, Code = form.Code, Description = form.Description,
			Version = form.Version, Status = form.Status, LayoutType = form.LayoutType, Purpose = form.Purpose,
			CoreFieldPolicyVersion = experience.CoreFieldPolicyVersion,
			ReviewedInquiryPredecessors = AdmissionInquiryVersionApproval.Read(form),
			PrintSettings = experience.PrintSettings ?? new(),
			FieldsPerRow = form.FieldsPerRow, DefaultLanguage = experience.DefaultLanguage,
			SupportedLanguages = experience.SupportedLanguages,
			ParentVersionId = form.ParentVersionId, PublishedAt = form.PublishedAt, PublishedBy = form.PublishedBy,
			ConcurrencyStamp = form.ConcurrencyStamp, CreationTime = form.CreationTime, CreatorId = form.CreatorId,
			LastModificationTime = form.LastModificationTime, LastModifierId = form.LastModifierId,
			SectionCount = sections.Count, Inheritance = AdmissionFormInheritanceMetadataStore.ReadPolicy(form),
			Sections = sections.Select(section =>
			{
				experience.Sections.TryGetValue(section.Code, out var sectionExperience);
				return new AdmissionFormSectionDto
				{
					Id = section.Id, FormDefinitionId = section.FormDefinitionId, Code = section.Code,
					Name = section.Name, DisplayOrder = section.DisplayOrder, VisibilityRuleJson = section.VisibilityRuleJson,
					StepId = section.StepId, StepCode = section.StepCode, StepName = section.StepName,
					StepDisplayOrder = section.StepDisplayOrder, StepVisibilityRuleJson = section.StepVisibilityRuleJson,
					IsRepeatable = sectionExperience?.IsRepeatable ?? false,
					MinEntries = sectionExperience?.MinEntries ?? 1,
					MaxEntries = sectionExperience?.MaxEntries ?? 1,
					EntryLabel = sectionExperience?.EntryLabel,
					Translations = sectionExperience?.Translations ?? new(StringComparer.OrdinalIgnoreCase),
					Fields = fields.Where(field => field.SectionId == section.Id).Select(field => new AdmissionFormFieldDto
					{
						Id = field.Id, FormDefinitionId = field.FormDefinitionId, SectionId = field.SectionId,
						Code = field.Code, Label = field.Label, FieldType = field.FieldType, BindingType = field.BindingType,
						FieldIdentity = AdmissionFormInheritanceMetadataStore.Identity(form, field, identities),
						TemplateParentAttestation = experience.TemplateParentAttestations.GetValueOrDefault(AdmissionFormInheritanceMetadataStore.Identity(form, field, identities)),
						InquirySectionPlacements = sectionExperience?.InquirySectionPlacements.GetValueOrDefault(field.Code),
						BindingKey = field.BindingKey, Placeholder = field.Placeholder, HelpText = field.HelpText,
						DefaultValue = field.DefaultValue, OptionsJson = field.OptionsJson, Required = field.Required,
						ReadOnly = field.ReadOnly, DisplayOrder = field.DisplayOrder, ValidationJson = field.ValidationJson,
						VisibilityRuleJson = field.VisibilityRuleJson, RequiredRuleJson = field.RequiredRuleJson,
						Translations = sectionExperience?.Fields.GetValueOrDefault(field.Code) ?? new(StringComparer.OrdinalIgnoreCase)
					}).ToList()
				};
			}).ToList()
		};
	}
	private static void EnsureConcurrency(AdmissionFormDefinition form, string? stamp) { if (string.IsNullOrWhiteSpace(stamp) || !string.Equals(form.ConcurrencyStamp, stamp, StringComparison.Ordinal)) throw new BusinessException("Admissions.FormConcurrencyConflict", "The form changed after it was opened. Reload and try again."); }
}
