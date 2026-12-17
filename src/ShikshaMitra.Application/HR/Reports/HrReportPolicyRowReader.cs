using ShikshaMitra.HR.Audit;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.Security.UserScope;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;

namespace ShikshaMitra.HR.Reports;

using static HrReportRowFormatting;

public class HrReportPolicyRowReader(
	IRepository<HrPolicyAssignment, Guid> policyAssignmentRepository,
	IRepository<HrAuditEvent, Guid> auditRepository,
	HrReportPolicyScopeService policyScopeService,
	HrAuditTrailAccessService auditAccess,
	IAsyncQueryableExecuter asyncExecuter) : ITransientDependency
{
	public async Task<List<Dictionary<string, string?>>> BuildRowsAsync(HrReportRequestDto input, UserScopeContext scope)
	{
		var result = await BuildRowsResultAsync(input, scope, exportAllRows: true);
		return result.Rows;
	}

	public async Task<HrReportRowsResult> BuildRowsResultAsync(HrReportRequestDto input, UserScopeContext scope, bool exportAllRows)
	{
		var query = await BuildCombinedPolicyQueryAsync(input, scope);
		var totalCount = await asyncExecuter.CountAsync(query);
		var sortedQuery = HrReportPolicyRowSort.Apply(query, input.Sorts);
		var skip = exportAllRows ? 0 : (input.Page - 1) * input.PageSize;
		var take = exportAllRows ? HrReportRequestProcessor.MaxExportRows : input.PageSize;
		var rows = await asyncExecuter.ToListAsync(sortedQuery.Skip(skip).Take(take));

		return new HrReportRowsResult(rows.Select(ToRow).ToList(), totalCount, true);
	}

	public async Task<HrReportRowsResult> BuildGroupedRowsResultAsync(
		HrReportRequestDto input,
		UserScopeContext scope,
		bool exportAllRows)
	{
		var groupField = input.Groups?.SingleOrDefault() ?? "recordType";
		var query = await BuildCombinedPolicyQueryAsync(input, scope);
		var keyedQuery = groupField switch
		{
			"action" => query.Select(x => new { Label = x.Action }),
			"isActive" => query.Select(x => new { Label = x.IsActive ?? string.Empty }),
			_ => query.Select(x => new { Label = x.RecordType })
		};
		var groupedQuery = keyedQuery.GroupBy(x => x.Label).Select(group => new
		{
			Label = group.Key,
			RowCount = group.Count()
		});

		var totalCount = await asyncExecuter.CountAsync(groupedQuery);
		var groups = await asyncExecuter.ToListAsync(groupedQuery);
		var rows = groups.Select(group => Row(
			(groupField, string.IsNullOrWhiteSpace(group.Label) ? "Unspecified" : group.Label),
			("rowCount", group.RowCount.ToString(System.Globalization.CultureInfo.InvariantCulture)))).ToList();
		return HrReportAggregateRows.BuildResult(rows, input, exportAllRows, totalCount, groupField);
	}

	private async Task<IQueryable<PolicyReportProjection>> BuildCombinedPolicyQueryAsync(
		HrReportRequestDto input,
		UserScopeContext scope)
	{
		var visibleAssignments = await policyScopeService.ApplyScopeAsync(await policyAssignmentRepository.GetQueryableAsync(), scope);
		var policyQuery = ApplyPolicyDateFilters(visibleAssignments, input);
		var wide = HrUserScopeAccess.HasHrWideAccess(scope);
		var allowed = await auditAccess.AllowedTypesAsync(wide);
		var auditQuery = ApplyAuditDateFilters(await auditRepository.GetQueryableAsync(), input)
			.Where(x => x.TenantId == scope.TenantId && Enumerable.Contains(allowed, x.EntityType))
			// Payroll review activity has its own permission and scope checks.
			.Where(x => x.EntityType != "payroll_run" || x.Action == HrAuditTrailQuery.PayrollLockedAction ||
				x.Action == HrAuditTrailQuery.PayrollPartiallyLockedAction);

		if (!wide)
		{
			auditQuery = auditQuery.Where(x => x.EntityType == "policy_assignment" &&
				visibleAssignments.Any(a => a.Id == x.EntityId));
		}

		var policyRows = policyQuery.Select(x => new PolicyReportProjection
		{
			RecordType = "Policy Assignment",
			Entity = x.TargetType.ToString(),
			Action = x.IsActive ? "Active" : "Inactive",
			Target = x.TargetDisplayName ?? x.TargetKey,
			EffectiveFrom = x.EffectiveFrom,
			EffectiveTo = x.EffectiveTo,
			IsActive = x.IsActive ? "Yes" : "No",
			OccurredAt = null,
			Summary = x.AssignmentReason,
			SortDate = x.EffectiveFrom
		});
		var auditRows = auditQuery.Select(x => new PolicyReportProjection
		{
			RecordType = "Audit",
			Entity = x.EntityType,
			Action = x.Action,
			Target = x.EntityName,
			EffectiveFrom = null,
			EffectiveTo = null,
			IsActive = null,
			OccurredAt = x.OccurredAt,
			Summary = x.Summary,
			SortDate = x.OccurredAt
		});

		return policyRows.Concat(auditRows);
	}

	private static IQueryable<HrPolicyAssignment> ApplyPolicyDateFilters(
		IQueryable<HrPolicyAssignment> query,
		HrReportRequestDto input)
	{
		if (input.Filters.FromDate.HasValue)
		{
			var from = DateTime.SpecifyKind(input.Filters.FromDate.Value.ToDateTime(TimeOnly.MinValue), DateTimeKind.Utc);
			query = query.Where(x => x.EffectiveFrom >= from);
		}

		if (input.Filters.ToDate.HasValue)
		{
			var to = DateTime.SpecifyKind(input.Filters.ToDate.Value.ToDateTime(TimeOnly.MaxValue), DateTimeKind.Utc);
			query = query.Where(x => x.EffectiveFrom <= to);
		}

		return query;
	}

	private static IQueryable<HrAuditEvent> ApplyAuditDateFilters(
		IQueryable<HrAuditEvent> query,
		HrReportRequestDto input)
	{
		if (input.Filters.FromDate.HasValue)
		{
			var from = TimeZoneInfo.ConvertTimeToUtc(input.Filters.FromDate.Value.ToDateTime(TimeOnly.MinValue), TimeZoneInfo.FindSystemTimeZoneById(input.Filters.TimeZone));
			query = query.Where(x => x.OccurredAt >= from);
		}

		if (input.Filters.ToDate.HasValue)
		{
			var to = TimeZoneInfo.ConvertTimeToUtc(input.Filters.ToDate.Value.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeZoneInfo.FindSystemTimeZoneById(input.Filters.TimeZone));
			query = query.Where(x => x.OccurredAt < to);
		}

		return query;
	}

	private static Dictionary<string, string?> ToRow(PolicyReportProjection row) => Row(
		("recordType", row.RecordType),
		("entity", row.Entity),
		("action", row.Action),
		("target", row.Target),
		("effectiveFrom", FormatDate(row.EffectiveFrom)),
		("effectiveTo", FormatDate(row.EffectiveTo)),
		("isActive", row.IsActive),
		("occurredAt", FormatDateTime(row.OccurredAt)),
		("summary", row.Summary));

}
