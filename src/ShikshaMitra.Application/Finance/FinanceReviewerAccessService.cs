using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Finance.Audit;
using ShikshaMitra.Security.UserScope;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;

namespace ShikshaMitra.Finance;

[RemoteService(false)]
public class FinanceReviewerAccessService(
	FinanceScopeAccessService scopeAccess,
	IUserScopeService userScopes,
	IUserScopeResolutionRepository identities,
	IRepository<FinanceAuditEvent, Guid> auditEvents)
	: ApplicationService, ITransientDependency
{
	private FinanceReportingReviewScope? cachedScope;
	private IUnitOfWork? cachedUnit;

	internal async Task<FinanceReportingReviewScope> GetReportingScopeAsync(CancellationToken cancellationToken = default)
	{
		if (!CurrentUser.Id.HasValue || !CurrentTenant.Id.HasValue)
			throw new AbpAuthorizationException("A school Finance reviewer is required.");
		var actorId = CurrentUser.Id.Value;
		var tenantId = CurrentTenant.Id.Value;
		cancellationToken.ThrowIfCancellationRequested();
		var unit = CurrentUnitOfWork;
		if (unit != null && unit == cachedUnit && cachedScope is { } cached &&
			cached.ActorId == actorId && cached.TenantId == tenantId)
			return cached;

		var isAdmin = await userScopes.IsAdminUserAsync(actorId, cancellationToken);
		var reportees = isAdmin ? [] : UserScopeService.ResolveReportingUsers(actorId,
			await identities.GetReportingHierarchyAsync(cancellationToken)).Where(id => id != actorId).ToArray();
		cancellationToken.ThrowIfCancellationRequested();
		cachedUnit = unit;
		return cachedScope = new FinanceReportingReviewScope(actorId, tenantId, isAdmin, reportees);
	}

	internal async Task<IQueryable<FinanceAuditEvent>> GetFamilyReviewReceiptsAsync(string action)
	{
		var tenantId = CurrentTenant.Id;
		return (await auditEvents.GetQueryableAsync()).Where(entry => entry.TenantId == tenantId &&
			entry.SubModuleCode == "family" && entry.EntityType == "family_command_receipt" && entry.Action == action);
	}

	internal async Task<bool> IsReportingReviewerAsync(
		Guid? makerId, Guid? requestId = null, Guid? academicYearId = null, string? familyAction = null,
		CancellationToken cancellationToken = default)
	{
		var scope = await GetReportingScopeAsync(cancellationToken);
		if (scope.ActorId == makerId) return false;
		if (scope.Allows(makerId)) return true;
		if (!makerId.HasValue || !requestId.HasValue || !academicYearId.HasValue || familyAction == null) return false;

		var receipts = await GetFamilyReviewReceiptsAsync(familyAction);
		return await AsyncExecuter.AnyAsync(receipts.Where(entry => entry.EntityId == requestId &&
			entry.AcademicYearId == academicYearId && entry.ActorUserId == makerId), cancellationToken);
	}

	public async Task EnsureReviewerCanDecideAsync(
		Guid makerUserId, Guid studentId, Guid academicYearId,
		string viewPermission, string decisionPermission, bool useRefundHistory = false,
		CancellationToken cancellationToken = default, Guid? requestId = null, string? familyAction = null)
	{
		if (!CurrentUser.Id.HasValue || !CurrentTenant.Id.HasValue || CurrentUser.Id == makerUserId)
			throw new AbpAuthorizationException("An independent Finance reviewer is required.");

		var actorId = CurrentUser.Id.Value;
		if (!await IsReportingReviewerAsync(makerUserId, requestId, academicYearId, familyAction, cancellationToken))
			throw new AbpAuthorizationException("Finance review is limited to your reporting hierarchy.");

		if (useRefundHistory)
		{
			await AuthorizationService.CheckAsync(decisionPermission);
			var scoped = await scopeAccess.GetRefundScopedStudentIdsQueryAsync(actorId,
				academicYearId, viewPermission, cancellationToken);
			if (!await AsyncExecuter.AnyAsync(scoped.Where(id => id == studentId), cancellationToken))
				throw new AbpAuthorizationException("Finance reviewer student access denied.");
			return;
		}

		await scopeAccess.EnsureReviewerStudentAccessibleAsync(studentId, academicYearId,
			viewPermission, decisionPermission, cancellationToken);
	}
}

internal sealed record FinanceReportingReviewScope(Guid ActorId, Guid TenantId, bool IsAdmin, Guid[] ReporteeIds)
{
	public bool Allows(Guid? makerId) => makerId != ActorId &&
		(IsAdmin || (makerId.HasValue && Enumerable.Contains(ReporteeIds, makerId.Value)));
}
