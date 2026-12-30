using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Students.Dashboard;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public partial class AdmissionPipelineReadService
{
	internal async Task<List<StudentAdminDashboardActivityWorkflowDto>> GetAdminWorkflowStagesAsync(
		AdmissionPipelineListInput scope, IQueryable<AdmissionOffering> scopedOfferings, StudentModuleDashboardFilter filter,
		DateTime asOf)
	{
		// Derive occupancy from the exact pipeline population, including legacy stage versions and unassigned cases.
		var rows = await GetQueryAsync(scope);
		var scopedApplications = await access.GetScopedApplicationsAsync();
		var stageQuery = await stages.GetQueryableAsync();
		var offset = (int)AdmissionAssessmentSchedulingService.SchoolTimeZone().BaseUtcOffset.TotalMinutes;
		var actual = await AsyncExecuter.ToListAsync(
			from row in rows
			join application in scopedApplications on row.Id equals application.Id
			join stage in stageQuery on row.CurrentStageInstanceId equals (Guid?)stage.Id into matchedStages
			from stage in matchedStages.DefaultIfEmpty()
			group row by new
			{
				WorkflowId = application.WorkflowDefinitionId,
				StageId = stage == null ? (Guid?)null : stage.DefinitionStageId,
				Name = stage == null ? null : stage.Name,
				EnteredDate = stage == null || !stage.EnteredAt.HasValue ? (DateTime?)null : stage.EnteredAt.Value.AddMinutes(offset).Date
			} into groupRows
			select new { groupRows.Key.WorkflowId, groupRows.Key.StageId, groupRows.Key.Name, groupRows.Key.EnteredDate, Count = groupRows.Count() });
		var workflowIds = actual.Select(row => row.WorkflowId).Distinct().ToArray();
		var versions = await LazyServiceProvider.LazyGetRequiredService<IRepository<AdmissionWorkflowDefinition, Guid>>().GetQueryableAsync();
		var configuredWorkflows = await AsyncExecuter.ToListAsync(versions.Where(version => version.TenantId == CurrentTenant.Id &&
			(Enumerable.Contains(workflowIds, version.Id) ||
			 ((version.Status == AdmissionWorkflowStatus.Published || version.Status == AdmissionWorkflowStatus.Superseded) &&
			  scopedOfferings.Any(offering => offering.WorkflowDefinitionId == version.Id))))
			.Select(row => new { row.Id, row.Name, row.Version }));
		var configuredIds = configuredWorkflows.Select(row => row.Id).ToArray();
		var configuredStages = await AsyncExecuter.ToListAsync((await definitions.GetQueryableAsync())
			.Where(row => Enumerable.Contains(configuredIds, row.WorkflowDefinitionId))
			.OrderBy(row => row.DisplayOrder).ThenBy(row => row.Id)
			.Select(row => new { row.WorkflowDefinitionId, row.Id, row.Name }));
		var today = AdmissionReportCriteria.LocalDate(asOf);
		var results = new List<StudentAdminDashboardActivityWorkflowDto>();
		foreach (var workflow in configuredWorkflows.OrderBy(row => row.Name, StringComparer.OrdinalIgnoreCase).ThenByDescending(row => row.Version).ThenBy(row => row.Id))
		{
			var stageInfo = configuredStages.Where(row => row.WorkflowDefinitionId == workflow.Id)
				.Select(row => (Id: (Guid?)row.Id, Label: row.Name)).ToList();
			var actualForWorkflow = actual.Where(row => row.WorkflowId == workflow.Id).ToList();
			foreach (var row in actualForWorkflow.Where(row => stageInfo.All(info => info.Id != row.StageId)))
				if (stageInfo.All(info => info.Id != row.StageId)) stageInfo.Add((row.StageId, row.Name ?? "No current stage"));
			var buckets = new List<StudentAdminDashboardActivityStageDto>();
			foreach (var group in stageInfo.GroupBy(row => (Unassigned: !row.Id.HasValue, Label: row.Label.Trim()), StageLabelComparer.Instance))
			{
				var ids = group.Select(row => row.Id).Distinct().ToArray();
				var groupRows = actualForWorkflow.Where(row => ids.Contains(row.StageId)).ToList();
				var count = groupRows.Sum(row => row.Count);
				var known = groupRows.Where(row => row.EnteredDate.HasValue).ToList();
				var knownCount = known.Sum(row => row.Count);
				decimal? average = knownCount == 0 ? null : Math.Round(known.Sum(row =>
					(decimal)Math.Max(0, today.DayNumber - DateOnly.FromDateTime(row.EnteredDate!.Value).DayNumber) * row.Count) / knownCount, 1);
				var stageQueryParams = group.Key.Unassigned ? "&dashboardUnassignedStage=true" :
					string.Concat(ids.Select(id => $"&dashboardStageDefinitionIds={id:D}"));
				var href = filter.Link($"/student/admissions/pipeline?dashboardWorkflowId={workflow.Id:D}{stageQueryParams}");
				buckets.Add(new(group.Key.Unassigned ? "unassigned" : ids[0]!.Value.ToString(), group.Key.Label, count, average, href));
			}
			results.Add(new(workflow.Id, workflow.Name, workflow.Version, buckets));
		}
		return results;
	}

	private sealed class StageLabelComparer : IEqualityComparer<(bool Unassigned, string Label)>
	{
		public static readonly StageLabelComparer Instance = new();
		public bool Equals((bool Unassigned, string Label) x, (bool Unassigned, string Label) y) =>
			x.Unassigned == y.Unassigned && StringComparer.OrdinalIgnoreCase.Equals(x.Label, y.Label);
		public int GetHashCode((bool Unassigned, string Label) value) => HashCode.Combine(value.Unassigned, StringComparer.OrdinalIgnoreCase.GetHashCode(value.Label));
	}
}
