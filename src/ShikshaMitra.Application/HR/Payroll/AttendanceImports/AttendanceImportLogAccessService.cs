using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.Employees;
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
	IRepository<AttendanceImportRow, Guid> rows,
	IUserScopeService scopes,
	HrEmployeeScopeQueryService staffScopes,
	IPayrollInputRevisionStore payrollFence)
	: ApplicationService, ITransientDependency
{
	internal async Task<IQueryable<ScopedImportBatch>> GetVisibleBatchesAsync()
	{
		var query = await batches.GetQueryableAsync();
		var scope = await GetScopeAsync();
		if (HrUserScopeAccess.HasHrWideAccess(scope))
			return query.Select(batch => new ScopedImportBatch
			{
				Batch = batch, HasFullBatchScope = true, SchoolWide = true
			});

		var importRows = await rows.GetQueryableAsync();
		var authorizedCodes = await GetAuthorizedCodesAsync(scope);
		return query
			.Where(batch => importRows.Any(row =>
				row.BatchId == batch.Id && authorizedCodes.Contains(row.EmployeeCode.ToUpper())))
			.Select(batch => new ScopedImportBatch
			{
				Batch = batch,
				HasFullBatchScope = !importRows.Any(row =>
					row.BatchId == batch.Id && !authorizedCodes.Contains(row.EmployeeCode.ToUpper()))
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
		// Serialize lock changes, confirmation and row edits before reading mutable batch state.
		await payrollFence.LockAsync();
		return requireWholeBatch
			? await GetWholeBatchAsync(importId)
			: (await GetVisibleBatchAsync(importId)).Batch;
	}

	internal async Task<IQueryable<AttendanceImportRow>> GetVisibleRowsAsync(Guid importId)
	{
		var scope = await GetScopeAsync();
		var query = (await rows.GetQueryableAsync()).Where(x => x.BatchId == importId);
		if (HrUserScopeAccess.HasHrWideAccess(scope))
			return query;

		var authorizedCodes = await GetAuthorizedCodesAsync(scope);
		return query.Where(row => authorizedCodes.Contains(row.EmployeeCode.ToUpper()));
	}

	private async Task<UserScopeContext> GetScopeAsync()
	{
		var scope = await scopes.GetUserScopeAsync(CurrentUser.Id ?? throw new AbpAuthorizationException());
		if (!CurrentTenant.Id.HasValue || CurrentTenant.Id != scope.TenantId)
			throw new AbpAuthorizationException();

		staffScopes.EnsureHasConcreteHrAccess(scope, nameof(AttendanceImportLogAccessService));
		return scope;
	}

	private async Task<IQueryable<string>> GetAuthorizedCodesAsync(UserScopeContext scope)
	{
		var authorized = await staffScopes.BuildScopedEmployeeQueryAsync(scope);
		return authorized.Where(employee => employee.EmployeeCode != null && employee.EmployeeCode != "")
			.Select(employee => employee.EmployeeCode!.ToUpper());
	}
}

internal sealed class ScopedImportBatch
{
	public required AttendanceImportBatch Batch { get; init; }
	public bool HasFullBatchScope { get; init; }
	public bool SchoolWide { get; init; }

	// A raw upload can include columns or worksheets not represented by imported rows.
	public bool CanDownloadFile => HasFullBatchScope && (SchoolWide || Batch.OriginalFileBlobName == null);
}
