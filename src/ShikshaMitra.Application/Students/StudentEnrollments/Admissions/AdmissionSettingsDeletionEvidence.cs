using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Students.StudentEnrollments.Onboarding;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Data;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using StudentsPermissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Students;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

internal sealed record AdmissionSettingsDeletionUsage(bool HasUsage, int ApplicationCount,
	IReadOnlyList<AdmissionSettingsDeletionRecordDto> Records);

[RemoteService(false)]
public class AdmissionSettingsDeletionEvidence(
	IAdmissionInquiryRepository inquiries,
	IRepository<AdmissionApplication, Guid> applications,
	IRepository<AdmissionOffering, Guid> offerings,
	IRepository<AdmissionFormInstance, Guid> formInstances,
	IRepository<AdmissionApplicationWorkflowInstance, Guid> workflowInstances,
	IRepository<AdmissionApplicationStageInstance, Guid> stageInstances,
	IRepository<AdmissionWorkflowStageDefinition, Guid> definitions,
	IRepository<AdmissionInquiryManagement, Guid> inquiryManagement,
	IRepository<AdmissionActivity, Guid> activities,
	IRepository<StudentOnboardingCase, Guid> onboardingCases,
	AdmissionApplicationScopeAccessService applicationScope,
	AdmissionInquiryScopeAccessService inquiryScope,
	AdmissionOfferingConfigurationUsageService offeringUsage,
	IDataFilter filters) : ApplicationService, ITransientDependency
{
	private const int RecordLimit = 5;

	internal async Task<AdmissionSettingsDeletionUsage> GetUsageAsync(AdmissionDeletionTarget target, bool includeRecordNumbers)
	{
		if (target.Entity is AdmissionAssessmentSlotTemplate) return new(false, 0, []);
		// Evaluate against all tenant evidence, including closed and soft-deleted records. Only display active,
		// individually visible records while applying the matching View permission and academic scope.
		IQueryable<AdmissionInquiry> savedInquiries;
		IQueryable<AdmissionApplication> savedApplications;
		bool inquiryExists, hasUsage;
		int applicationCount;
		using (filters.Disable<ISoftDelete>())
		{
			savedInquiries = await QueryInquiriesAsync(target);
			savedApplications = await QueryApplicationsAsync(target, savedInquiries);
			inquiryExists = await AsyncExecuter.AnyAsync(savedInquiries);
			applicationCount = await AsyncExecuter.CountAsync(savedApplications);
			hasUsage = inquiryExists || applicationCount > 0 || target.Entity is AdmissionOffering offering &&
				(await offeringUsage.HasUsageAsync(offering) || await onboardingCases.AnyAsync(caseRow =>
					caseRow.TenantId == CurrentTenant.Id && caseRow.OfferingId == target.Id));
		}
		if (!includeRecordNumbers || !hasUsage) return new(hasUsage, applicationCount, []);
		var records = new List<AdmissionSettingsDeletionRecordDto>();
		if (inquiryExists && await AuthorizationService.IsGrantedAsync(StudentsPermissions.AdmissionInquiries.View))
		{
			var visible = await inquiryScope.GetScopedQueryAsync();
			var numbers = await AsyncExecuter.ToListAsync(savedInquiries.Where(row => !row.IsDeleted && visible.Any(allowed => allowed.Id == row.Id))
				.OrderBy(row => row.InquiryNumber).Select(row => row.InquiryNumber).Take(RecordLimit));
			records.AddRange(numbers.Select(number => new AdmissionSettingsDeletionRecordDto("Inquiry", number)));
		}
		if (applicationCount > 0 && await AuthorizationService.IsGrantedAsync(StudentsPermissions.AdmissionApplications.View))
		{
			var visible = await applicationScope.GetScopedApplicationsAsync();
			var numbers = await AsyncExecuter.ToListAsync(savedApplications.Where(row => !row.IsDeleted && visible.Any(allowed => allowed.Id == row.Id))
				.OrderBy(row => row.ApplicationNumber).Select(row => row.ApplicationNumber).Take(RecordLimit));
			records.AddRange(numbers.Select(number => new AdmissionSettingsDeletionRecordDto("Application", number)));
		}
		return new(hasUsage, applicationCount, records);
	}

	private async Task<IQueryable<AdmissionInquiry>> QueryInquiriesAsync(AdmissionDeletionTarget target)
	{
		var query = (await inquiries.GetQueryableAsync()).Where(row => row.TenantId == CurrentTenant.Id);
		var id = target.Id;
		if (target.Entity is AdmissionCycle)
		{
			var cycleOfferings = (await offerings.GetQueryableAsync()).Where(row => row.TenantId == CurrentTenant.Id && row.AdmissionCycleId == id);
			return query.Where(row => row.AdmissionCycleId == id || cycleOfferings.Any(offering => offering.Id == row.AdmissionOfferingId));
		}
		var metadata = await inquiries.GetVersionMetadataAsync(includeHistory: true);
		var historicalUsage = metadata.Where(row => row.HistoricalUsage != null && row.HistoricalUsage.Contains(id.ToString()));
		if (target.Entity is AdmissionOffering)
			return query.Where(row => row.AdmissionOfferingId == id || historicalUsage.Any(reference => reference.Id == row.Id));
		if (target.Entity is AdmissionPublicInquiryLink link)
		{
			var savedId = id.ToString("N");
			var savedIdDashed = id.ToString();
			var audit = (await activities.GetQueryableAsync())
				.Where(item => item.TenantId == CurrentTenant.Id && item.MetadataJson != null)
				.Select(item => new { item.ActivityType, item.InquiryId, Metadata = item.MetadataJson!.ToLower() });
			var consent = audit.Where(item => item.ActivityType == "PublicInquiryConsent" && item.Metadata.Contains("\"linkid\":\""));
			var exactConsent = consent.Where(item => item.Metadata.Contains(savedIdDashed) || item.Metadata.Contains(savedId));
			var staffCaptures = audit.Where(item => item.ActivityType == "InquiryCreated" && item.Metadata.Contains("\"ispublic\":false"));
			// Older captures can establish their source through the consent audit. If provenance is still
			// missing, conservatively protect links that existed when the inquiry was saved in that period.
			return from row in query
				   join source in metadata on row.Id equals source.Id
				   where (source.PublicLinkId != null && (source.PublicLinkId.ToLower() == savedId || source.PublicLinkId.ToLower() == savedIdDashed)) ||
					   ((source.PublicLinkId == null || source.PublicLinkId == "") && (exactConsent.Any(item => item.InquiryId == row.Id) ||
						(row.AdmissionCycleId == link.AdmissionCycleId && row.CreationTime >= link.CreationTime &&
						 !consent.Any(item => item.InquiryId == row.Id) && !staffCaptures.Any(item => item.InquiryId == row.Id))))
				   select row;
		}
		var purpose = (target.Entity as AdmissionFormDefinition)?.Purpose;
		var canonical = id.ToString();
		var compact = id.ToString("N");
		var exactCaptures = purpose == AdmissionFormPurpose.Inquiry
			? metadata.Where(row => row.CapturedDefinition != null && (row.CapturedDefinition.ToLower() == canonical || row.CapturedDefinition.ToLower() == compact))
			: metadata.Where(_ => false);
		var possiblePins = await AsyncExecuter.ToListAsync(metadata.Where(row => row.PinJson != null &&
			(row.PinJson.ToLower().Contains(canonical) || row.PinJson.ToLower().Contains(compact))));
		var pinned = possiblePins.Where(row => ReadVersion(row.PinJson!, purpose) == id).Select(row => row.Id).ToArray();
		var historical = await GetLegacyOfferingIdsAsync(id, purpose);
		var versionReferences = query.Where(row => exactCaptures.Any(known => known.Id == row.Id) ||
			historicalUsage.Any(reference => reference.Id == row.Id) || Enumerable.Contains(pinned, row.Id) ||
			(row.AdmissionOfferingId.HasValue && Enumerable.Contains(historical, row.AdmissionOfferingId.Value) &&
			 metadata.Any(source => source.Id == row.Id && source.PinJson == null)));
		if (target.Entity is not AdmissionWorkflowDefinition) return versionReferences;
		var stageQuery = (await definitions.GetQueryableAsync()).Where(stage => stage.WorkflowDefinitionId == id);
		var management = (await inquiryManagement.GetQueryableAsync()).Where(state => state.TenantId == CurrentTenant.Id &&
			stageQuery.Any(stage => stage.Id == state.StageDefinitionId));
		return query.Where(row => versionReferences.Any(reference => reference.Id == row.Id) || management.Any(state => state.InquiryId == row.Id));
	}

	private async Task<Guid[]> GetLegacyOfferingIdsAsync(Guid id, AdmissionFormPurpose? purpose)
	{
		var tenant = CurrentTenant.Id;
		var configs = await AsyncExecuter.ToListAsync((await offerings.GetQueryableAsync()).Where(row => row.TenantId == tenant)
			.Select(row => new { row.Id, row.InquiryFormDefinitionId, row.ApplicationFormDefinitionId, row.WorkflowDefinitionId, row.ExtraProperties }));
		return configs.Where(row => row.ExtraProperties.TryGetValue(AdmissionIntakeVersions.InitialProperty, out var saved) && saved?.ToString() is string pin
			? ReadVersion(pin, purpose) == id
			: (purpose switch
			{
				AdmissionFormPurpose.Inquiry => row.InquiryFormDefinitionId,
				AdmissionFormPurpose.Registration => row.ApplicationFormDefinitionId,
				null => row.WorkflowDefinitionId,
				_ => null
			}) == id).Select(row => row.Id).ToArray();
	}

	private async Task<IQueryable<AdmissionApplication>> QueryApplicationsAsync(AdmissionDeletionTarget target, IQueryable<AdmissionInquiry> savedInquiries)
	{
		var tenant = CurrentTenant.Id;
		var query = (await applications.GetQueryableAsync()).Where(row => row.TenantId == tenant);
		var id = target.Id;
		switch (target.Entity)
		{
			case AdmissionCycle:
				var cycleOfferings = (await offerings.GetQueryableAsync()).Where(row => row.TenantId == tenant && row.AdmissionCycleId == id);
				return query.Where(row => row.AdmissionCycleId == id || cycleOfferings.Any(offering => offering.Id == row.AdmissionOfferingId));
			case AdmissionOffering:
				return query.Where(row => row.AdmissionOfferingId == id);
			case AdmissionFormDefinition:
				var forms = (await formInstances.GetQueryableAsync()).Where(form => form.TenantId == tenant && form.FormDefinitionId == id);
				query = query.Where(row => row.FormDefinitionId == id || forms.Any(form => form.ApplicationId == row.Id) ||
					savedInquiries.Any(inquiry => inquiry.Id == row.InquiryId));
				return query;
			case AdmissionWorkflowDefinition:
				var instances = (await workflowInstances.GetQueryableAsync()).Where(workflow => workflow.TenantId == tenant);
				var stages = (await stageInstances.GetQueryableAsync()).Where(stage => stage.TenantId == tenant);
				var workflowDefinitions = (await definitions.GetQueryableAsync()).Where(stage => stage.WorkflowDefinitionId == id);
				return query.Where(row => row.WorkflowDefinitionId == id || instances.Any(workflow => workflow.ApplicationId == row.Id &&
					(workflow.WorkflowDefinitionId == id || stages.Any(stage => stage.WorkflowInstanceId == workflow.Id &&
					 workflowDefinitions.Any(definition => definition.Id == stage.DefinitionStageId)))));
			default:
				return query.Where(row => savedInquiries.Any(inquiry => inquiry.Id == row.InquiryId));
		}
	}

	private static Guid? ReadVersion(string text, AdmissionFormPurpose? purpose)
	{
		try
		{
			var pin = JsonSerializer.Deserialize<AdmissionIntakeVersions>(text);
			return purpose switch
			{
				AdmissionFormPurpose.Inquiry => pin?.InquiryFormId,
				AdmissionFormPurpose.Registration => pin?.RegistrationFormId,
				null => pin?.WorkflowId,
				_ => null
			};
		}
		catch (JsonException) { return null; }
	}
}
