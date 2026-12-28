using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HostTenants;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.Security.UserScope;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.HR.Payroll.AttendanceImports;

[RemoteService(false)]
public class AttendanceImportLogAccessService(
	IRepository<AttendanceImportBatch, Guid> batches,
	Lazy<IRepository<AttendanceImportRow, Guid>> rows,
	HrUserScopeAccessService scopes,
	HrEmployeeScopeQueryService staffScopes,
	IPayrollInputRevisionStore payrollFence,
	IHostTenantHrAvailabilityStore availabilityStore)
	: ApplicationService, ITransientDependency
{
	internal async Task<IQueryable<ScopedImportBatch>> GetVisibleBatchesAsync()
	{
		var scope = await GetScopeAsync();
		var query = (await batches.GetQueryableAsync()).Where(batch => batch.TenantId == scope.TenantId);
		if (HrUserScopeAccess.HasHrWideAccess(scope))
			return query.Select(batch => new ScopedImportBatch
			{
				Batch = batch, HasFullBatchScope = true, SchoolWide = true
			});

		var importRows = (await rows.Value.GetQueryableAsync()).Where(row => row.TenantId == scope.TenantId);
		var employees = await staffScopes.BuildScopedEmployeeQueryAsync(scope);
		var fileRows = RestrictFileRows(importRows, employees);
		var integrationRows = RestrictIntegrationRows(importRows, employees);
		return query
			.Where(batch => batch.RunSource == AttendanceImportRunSource.Integration
				? integrationRows.Any(row => row.BatchId == batch.Id)
				: fileRows.Any(row => row.BatchId == batch.Id))
			.Select(batch => new ScopedImportBatch
			{
				Batch = batch,
				HasFullBatchScope = batch.RunSource == AttendanceImportRunSource.Integration
					? !importRows.Any(row => row.BatchId == batch.Id &&
						(!row.AcceptedEmployeeId.HasValue || !employees.Any(employee => employee.Id == row.AcceptedEmployeeId)))
					: !importRows.Any(row => row.BatchId == batch.Id && !fileRows.Any(visible => visible.Id == row.Id))
			});
	}

	internal async Task<ScopedImportBatch> GetVisibleBatchAsync(Guid importId)
	{
		var query = await GetVisibleBatchesAsync();
		return await AsyncExecuter.FirstOrDefaultAsync(query.Where(x => x.Batch.Id == importId))
			?? throw new EntityNotFoundException(typeof(AttendanceImportBatch), importId);
	}

	internal async Task<AttendanceImportBatch> GetWholeBatchAsync(Guid importId, bool downloadFile = false)
	{
		var access = await GetVisibleBatchAsync(importId);
		if (!access.HasFullBatchScope || (downloadFile && !access.CanDownloadFile))
			throw new AbpAuthorizationException();

		return access.Batch;
	}

	internal async Task<AttendanceImportBatch> GetBatchForUpdateAsync(Guid importId, bool requireWholeBatch)
	{
		await availabilityStore.EnsureSharedDatabaseAsync();
		await payrollFence.LockAsync();
		return requireWholeBatch
			? await GetWholeBatchAsync(importId)
			: (await GetVisibleBatchAsync(importId)).Batch;
	}

	internal async Task<IQueryable<AttendanceImportRow>> GetVisibleRowsAsync(AttendanceImportBatch batch)
	{
		var scope = await GetScopeAsync();
		var query = (await rows.Value.GetQueryableAsync()).Where(row => row.BatchId == batch.Id && row.TenantId == scope.TenantId);
		if (HrUserScopeAccess.HasHrWideAccess(scope))
			return query;

		var employees = await staffScopes.BuildScopedEmployeeQueryAsync(scope);
		return batch.RunSource == AttendanceImportRunSource.Integration
			? RestrictIntegrationRows(query, employees)
			: RestrictFileRows(query, employees);
	}

	internal async Task PopulateScopedIntegrationCountsAsync(IReadOnlyCollection<ScopedImportBatch> page)
	{
		var partialBatches = page.Where(item => !item.HasFullBatchScope &&
			item.Batch.RunSource == AttendanceImportRunSource.Integration && item.Batch.Status == AttendanceImportBatchStatus.Confirmed).ToList();
		if (partialBatches.Count == 0)
			return;

		var ids = partialBatches.Select(item => item.Batch.Id).ToArray();
		var scope = await GetScopeAsync();
		var employees = await staffScopes.BuildScopedEmployeeQueryAsync(scope);
		var candidates = (await rows.Value.GetQueryableAsync()).Where(row => row.TenantId == scope.TenantId &&
			Enumerable.Contains(ids, row.BatchId));
		var counted = await AsyncExecuter.ToListAsync(RestrictIntegrationRows(candidates, employees)
			.GroupBy(row => row.BatchId)
			.Select(group => new
			{
				BatchId = group.Key,
				Total = group.Count(),
				Created = group.Count(row => row.Action == "create"),
				Replaced = group.Count(row => row.Action == "replace")
			}));
		var counts = counted.ToDictionary(item => item.BatchId);
		foreach (var item in partialBatches)
		{
			var count = counts.GetValueOrDefault(item.Batch.Id);
			item.VisibleCounts = count is null ? new(0, 0, 0) : new(count.Total, count.Created, count.Replaced);
		}
	}

	private async Task<UserScopeContext> GetScopeAsync()
	{
		var scope = await scopes.GetUserScopeAsync(CurrentUser.Id ?? throw new AbpAuthorizationException());
		if (!CurrentTenant.Id.HasValue || CurrentTenant.Id != scope.TenantId)
			throw new AbpAuthorizationException();

		staffScopes.EnsureHasConcreteHrAccess(scope, nameof(AttendanceImportLogAccessService));
		return scope;
	}

	private static IQueryable<AttendanceImportRow> RestrictFileRows(
		IQueryable<AttendanceImportRow> importRows, IQueryable<Employee> employees)
	{
		var codes = employees.Where(employee => employee.EmployeeCode != null && employee.EmployeeCode != "")
			.Select(employee => employee.EmployeeCode!.ToUpper());
		return importRows.Where(row => codes.Contains(row.EmployeeCode.ToUpper()));
	}

	private static IQueryable<AttendanceImportRow> RestrictIntegrationRows(
		IQueryable<AttendanceImportRow> importRows, IQueryable<Employee> employees) =>
		importRows.Where(row => row.AcceptedEmployeeId.HasValue && employees.Any(employee => employee.Id == row.AcceptedEmployeeId));
}

internal sealed class ScopedImportBatch
{
	public required AttendanceImportBatch Batch { get; init; }
	public bool HasFullBatchScope { get; init; }
	public bool SchoolWide { get; init; }
	public ScopedIntegrationCounts? VisibleCounts { get; set; }

	public bool CanDownloadFile => HasFullBatchScope && (SchoolWide || Batch.OriginalFileBlobName == null);
}

internal sealed record ScopedIntegrationCounts(int Total, int Created, int Replaced);
