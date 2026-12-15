using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Threading.Tasks;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public class AdmissionWorkflowReadService(
	IRepository<AdmissionWorkflowDefinition, Guid> workflowRepository,
	IRepository<AdmissionOffering, Guid> offeringRepository,
	IRepository<AdmissionApplication, Guid> applicationRepository,
	AdmissionWorkflowDefinitionStore definitionStore)
	: ApplicationService, ITransientDependency
{
	public async Task<PagedResultDto<AdmissionWorkflowDto>> GetListAsync(AdmissionWorkflowListInput input)
	{
		var query = await workflowRepository.GetQueryableAsync();
		var offeringUsage = await offeringRepository.GetQueryableAsync();
		var applicationUsage = await applicationRepository.GetQueryableAsync();
		var search = input.Search?.Trim();
		query = query.Where(workflow =>
			(!input.Status.HasValue || workflow.Status == input.Status) &&
			(!input.Version.HasValue || workflow.Version == input.Version) &&
			(!input.CreatedFrom.HasValue || workflow.CreationTime >= input.CreatedFrom.Value) &&
			(!input.CreatedTo.HasValue || workflow.CreationTime <= input.CreatedTo.Value) &&
			(!input.IsUsed.HasValue || input.IsUsed.Value ==
				(offeringUsage.Any(offering => offering.WorkflowDefinitionId == workflow.Id) ||
				 applicationUsage.Any(application => application.WorkflowDefinitionId == workflow.Id))) &&
			(string.IsNullOrWhiteSpace(search) || workflow.Name.Contains(search) || workflow.Code.Contains(search)));

		var filtered = AdmissionWorkflowColumnFilters.Apply(query.Select(workflow => new AdmissionWorkflowColumnFilterRow
		{
			Id = workflow.Id,
			Name = workflow.Name,
			Version = workflow.Version,
			OfferingCount = offeringUsage.Count(offering => offering.WorkflowDefinitionId == workflow.Id),
			LastModificationTime = workflow.LastModificationTime ?? workflow.CreationTime,
			PublishedAt = workflow.PublishedAt
		}), input.ColumnFilters);
		query = query.Where(workflow => filtered.Any(row => row.Id == workflow.Id));
		var count = await AsyncExecuter.CountAsync(query);
		var workflows = await AsyncExecuter.ToListAsync(
			Sort(query, offeringUsage, input.Sorting).ThenBy(workflow => workflow.Id).Skip(input.SkipCount).Take(input.MaxResultCount));
		var ids = workflows.Select(workflow => workflow.Id).ToList();
		var offeringCounts = await GetOfferingCountsAsync(ids);
		var campusCounts = await GetCampusCountsAsync(ids);
		var applicationCounts = await GetApplicationCountsAsync(ids);
		var items = workflows.Select(workflow =>
		{
			var dto = AdmissionWorkflowMapper.ToDto(workflow);
			dto.OfferingCount = offeringCounts.GetValueOrDefault(workflow.Id);
			dto.CampusCount = campusCounts.GetValueOrDefault(workflow.Id);
			dto.ApplicationCount = applicationCounts.GetValueOrDefault(workflow.Id);
			return dto;
		}).ToList();
		return new PagedResultDto<AdmissionWorkflowDto>(count, items);
	}

	public async Task<AdmissionWorkflowDto> GetAsync(Guid id) =>
		await definitionStore.GetDtoAsync(await definitionStore.GetAsync(id));

	public async Task<List<AdmissionWorkflowDto>> GetVersionHistoryAsync(Guid id)
	{
		var workflow = await definitionStore.GetAsync(id);
		var query = await workflowRepository.GetQueryableAsync();
		var versions = await AsyncExecuter.ToListAsync(query
			.Where(candidate => candidate.Code == workflow.Code)
			.OrderByDescending(candidate => candidate.Version));
		var ids = versions.Select(version => version.Id).ToList();
		var offeringCounts = await GetOfferingCountsAsync(ids);
		var campusCounts = await GetCampusCountsAsync(ids);
		var applicationCounts = await GetApplicationCountsAsync(ids);
		var result = await definitionStore.GetDtosAsync(versions);
		foreach (var dto in result)
		{
			dto.OfferingCount = offeringCounts.GetValueOrDefault(dto.Id);
			dto.CampusCount = campusCounts.GetValueOrDefault(dto.Id);
			dto.ApplicationCount = applicationCounts.GetValueOrDefault(dto.Id);
		}
		return result;
	}

	public async Task<bool> IsInUseAsync(Guid id)
	{
		var offerings = await offeringRepository.GetQueryableAsync();
		var applications = await applicationRepository.GetQueryableAsync();
		return await AsyncExecuter.AnyAsync(offerings.Where(offering => offering.WorkflowDefinitionId == id)) ||
			await AsyncExecuter.AnyAsync(applications.Where(application => application.WorkflowDefinitionId == id));
	}

	public IReadOnlyList<AdmissionWorkflowStageTypeMetadataDto> GetStageTypes() =>
		AdmissionWorkflowStageTypeRegistry.All.Select(metadata => new AdmissionWorkflowStageTypeMetadataDto
		{
			Type = metadata.Type,
			DisplayName = metadata.DisplayName,
			Description = metadata.Description,
			Icon = metadata.Icon,
			DefaultColor = metadata.DefaultColor,
			SupportedConfiguration = metadata.SupportedConfiguration,
			RuntimeHandler = metadata.RuntimeHandler,
			NextRequiredAction = metadata.NextRequiredAction,
			CanBeEntryStage = metadata.CanBeEntryStage,
			CanBeTerminalStage = metadata.CanBeTerminalStage,
			SupportsFormAttachment = metadata.SupportsFormAttachment,
			SupportsConditions = metadata.SupportsConditions,
			IsRuntimeReady = metadata.IsRuntimeReady,
			IsSelectable = metadata.IsSelectable,
			IsDeprecated = metadata.IsDeprecated,
			ReplacementGuidance = metadata.ReplacementGuidance
		}).ToList();

	private async Task<Dictionary<Guid, int>> GetOfferingCountsAsync(List<Guid> ids)
	{
		var query = await offeringRepository.GetQueryableAsync();
		var counts = await AsyncExecuter.ToListAsync(query
			.Where(offering => offering.WorkflowDefinitionId.HasValue && ids.Contains(offering.WorkflowDefinitionId.Value))
			.GroupBy(offering => offering.WorkflowDefinitionId!.Value)
			.Select(group => new { Id = group.Key, Count = group.Count() }));
		return counts.ToDictionary(item => item.Id, item => item.Count);
	}

	private async Task<Dictionary<Guid, int>> GetApplicationCountsAsync(List<Guid> ids)
	{
		var query = await applicationRepository.GetQueryableAsync();
		var counts = await AsyncExecuter.ToListAsync(query
			.Where(application => ids.Contains(application.WorkflowDefinitionId))
			.GroupBy(application => application.WorkflowDefinitionId)
			.Select(group => new { Id = group.Key, Count = group.Count() }));
		return counts.ToDictionary(item => item.Id, item => item.Count);
	}

	private async Task<Dictionary<Guid, int>> GetCampusCountsAsync(List<Guid> ids)
	{
		var query = await offeringRepository.GetQueryableAsync();
		var counts = await AsyncExecuter.ToListAsync(query
			.Where(offering => offering.WorkflowDefinitionId.HasValue &&
				offering.CampusId.HasValue && ids.Contains(offering.WorkflowDefinitionId.Value))
			.GroupBy(offering => offering.WorkflowDefinitionId!.Value)
			.Select(group => new
			{
				Id = group.Key,
				Count = group.Select(offering => offering.CampusId!.Value).Distinct().Count()
			}));
		return counts.ToDictionary(item => item.Id, item => item.Count);
	}

	private static IOrderedQueryable<AdmissionWorkflowDefinition> Sort(
		IQueryable<AdmissionWorkflowDefinition> query,
		IQueryable<AdmissionOffering> offeringUsage,
		string? sorting) => sorting?.Trim().ToLowerInvariant() switch
	{
		"name" => query.OrderBy(workflow => workflow.Name),
		"name desc" => query.OrderByDescending(workflow => workflow.Name),
		"code" => query.OrderBy(workflow => workflow.Code).ThenByDescending(workflow => workflow.Version),
		"version" => query.OrderBy(workflow => workflow.Version),
		"version desc" => query.OrderByDescending(workflow => workflow.Version),
		"status" => query.OrderBy(workflow => workflow.Status),
		"status desc" => query.OrderByDescending(workflow => workflow.Status),
		"statuslabel" => query.OrderBy(StatusLabel),
		"statuslabel desc" => query.OrderByDescending(StatusLabel),
		"offeringcount" => query.OrderBy(workflow => offeringUsage.Count(offering => offering.WorkflowDefinitionId == workflow.Id)),
		"offeringcount desc" => query.OrderByDescending(workflow => offeringUsage.Count(offering => offering.WorkflowDefinitionId == workflow.Id)),
		"publishedat" => query.OrderBy(workflow => workflow.PublishedAt),
		"publishedat desc" => query.OrderByDescending(workflow => workflow.PublishedAt),
		"lastmodificationtime" => query.OrderBy(workflow => workflow.LastModificationTime ?? workflow.CreationTime),
		_ => query.OrderByDescending(workflow => workflow.LastModificationTime ?? workflow.CreationTime)
	};

	private static readonly Expression<Func<AdmissionWorkflowDefinition, string>> StatusLabel = workflow =>
		workflow.Status == AdmissionWorkflowStatus.Draft ? "Draft" :
		workflow.Status == AdmissionWorkflowStatus.Published ? "Published" :
		workflow.Status == AdmissionWorkflowStatus.Archived ? "Archived" :
		workflow.Status == AdmissionWorkflowStatus.Validated ? "Validated" :
		workflow.Status == AdmissionWorkflowStatus.SubmittedForApproval ? "Submitted" :
		workflow.Status == AdmissionWorkflowStatus.Approved ? "Approved" :
		workflow.Status == AdmissionWorkflowStatus.Scheduled ? "Scheduled" : "Superseded";
}
